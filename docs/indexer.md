# File index (GlazeIndex): Everything-style search and folder sizes

Status: **runs as the logged-on user, no admin** (since 2026-12-02; until then it could also run as a Windows service).
GlazeIndex knows every file and folder this user can list on the NTFS drives you turn on, kept current from the NTFS
change journal, with every folder's size and file count, and serves:

- **GlazeLauncher:** file and folder results (`tooltips`, `dragon tooltips` → `D:\Dragon Age Mods\Detailed Tooltips-248`,
  path fragments such as `Dragon Age Mods\Detailed Tooltips`, filters such as `*.zip` or `in:D:\Mods`), then Open,
  Terminal / PowerShell / cmd here, Open file location, Copy path.
  See `docs/launcher.md`. The launcher also starts GlazeIndex (`fileIndex.autoStart`).
- **Zebar storage popup (backend ready, view not built):** the space map (`children`), largest files, space by file type.
- **Settings:** the launcher's File index page (drives on/off, excluded folders, demoted names) through the pipe.

Backlog items: "File and folder index, Everything-style" (Launcher) and "Space map, TreeSize-style" (Zebar: storage).

## Running it

```powershell
GlazeIndex.exe --user            # start in the background (no window, no inherited handles); says what happened
GlazeIndex.exe --enable C:       # first time only: drives are opt-in
GlazeIndex.exe --stop            # save and stop (the pipe's "quit")
GlazeIndex.exe --user-console    # run in this terminal instead (Enter stops it)
GlazeIndex.exe --version         # the release and commit it was built from (the log's start line and status say it too)
# requests to the running index (prints JSON):
GlazeIndex.exe --status | --settings | --enable D: | --disable D: | --exclude D:\Private | --unexclude D:\Private | --rescan D:
GlazeIndex.exe --search dragon tooltips | --children D:\ | --largest C:\ | --types E:\ | --recent
GlazeIndex.exe --request '{"op":"children","path":"D:\\","sort":"name"}'
```

`--user` reports one of: started (pid), already running for this user, or not started because another process serves the
pipe (an older GlazeIndex service, another user's GlazeIndex). The old service flags (`--install`, `--uninstall`,
`--service`, `--console`) now only say the mode was removed.

Something has to start it at logon: GlazeLauncher does (`fileIndex.autoStart`, on by default). When the launcher starts or a
request finds the pipe unreachable, it runs `GlazeIndex.exe --user` (from `fileIndex.exePath`, next to the launcher, or
`%LOCALAPPDATA%\Programs\GlazeIndex\`), at most once a minute. Keep the exe in a stable place, not `target\release`, so a
rebuild can't lock it. Starting it from an agent's shell instead ties it to that process tree, which can end it silently;
let the launcher start it (search for something new in the launcher; the same text again is answered from its cache). A
start through `glazewm command shell-exec …\GlazeIndex.exe --user` works as well and searches as fast (it turns Windows'
power throttling off at start; see Quality of service).

To update it: `GlazeIndex.exe --stop`, copy the new exe over the old one, then let the launcher start it as above.

## Current state

The home PC runs the per-user build. The old Windows service is stopped and disabled. GlazeIndex imported its settings,
and C:, D:, and E: are ready and return search results.
The faster-search build (2026-12-16) is running at home since 2026-12-19. The live index and launcher find files by a pasted partial path, including one
with a leading slash.

| What | Where |
|---|---|
| Source | `indexer/` (Rust; plain Win32 calls, `serde`/`serde_json` for settings and requests). `src/main.rs` → `GlazeIndex.exe`; `src/probe.rs` → `index-probe.exe` (the measuring prototype that reads the MFT, admin, standalone) |
| Exe | `%LOCALAPPDATA%\Programs\GlazeIndex\GlazeIndex.exe` (or next to the launcher) |
| Settings | `%LOCALAPPDATA%\GlazeIndex\settings.json` (owned by GlazeIndex; change it through the pipe, see Settings) |
| Log | `%LOCALAPPDATA%\GlazeIndex\index.log` (rotated at 1 MB to `index.log.old`, also while running) |
| Snapshots | `%LOCALAPPDATA%\GlazeIndex\data\vol-<serial>.glix` (only this user can read them: they list file names) |
| Pipe | `\\.\pipe\GlazeIndex` (SYSTEM and this user; remote clients refused) |
| Single instance | Mutex `Local\GlazeIndex.User`, and the pipe itself (claimed with `FILE_FLAG_FIRST_PIPE_INSTANCE`) |
| Tests | `cargo test` in `indexer/` (50, all on in-memory data, temp files or this process's own settings; see Tests) |

```powershell
cd indexer
cargo test --offline
cargo build --release --offline
```

**How it runs** (`run.rs`, `engine.rs`):

1. `--user` starts itself again detached. The background process takes the per-user mutex, then **claims the pipe** before
   it loads or walks anything (`pipe::claim`); if another process serves it, it logs that once and exits (code 4; 3 when it
   already runs for this user).
2. It reads the settings and finds the drives (`volumes.rs`: fixed and removable, keyed by volume serial), then runs one
   worker per drive that is turned on, present and NTFS. Changing the drive settings starts or stops workers on the fly
   (stopping cancels the blocked journal read; turning a drive off drops its index and snapshot). **Drives that come and
   go while it runs** are followed too: the session window hears Windows' `WM_DEVICECHANGE` (a drive letter added or
   removed, or any device change that changed the letters), and a second later the drives are checked again: a new
   turned-on drive starts, a drive that's gone saves its snapshot and stops, a drive under a new letter restarts there.
   Each worker also registers its drive's handle for removal notices, so a safe eject ("Eject" in Explorer) saves the
   index and closes every handle on the drive before Windows removes it, instead of failing with "in use"; if the
   removal is cancelled, the drive is indexed again.
3. Each worker opens the drive's root folder (any user can) and queries its USN journal. A drive without a journal says how
   to turn one on once from an admin terminal (`fsutil usn createjournal m=33554432 a=8388608 D:`); C: always has one.
4. It loads the snapshot if it was saved against the same journal ID and its position is still in the journal. Otherwise it
   **walks the drive** (`walk.rs`): a parallel walk (up to 8 threads, background I/O priority and EcoQoS) with
   `GetFileInformationByHandleEx(FileIdBothDirectoryInfo)` per folder, which returns each entry's NTFS file ID, size, time
   and attributes; then it saves a snapshot and replays the changes made during the walk. When a snapshot isn't used, the log
   says why (unreadable, journal recreated, journal no longer reaching back to it, ahead of it).
5. It follows the journal with `FSCTL_READ_UNPRIVILEGED_USN_JOURNAL` on the root-folder handle: blocking reads, a batch at a
   time. These records have **no names**, so each changed file is opened by ID once per batch for its name, size, time and
   attributes (`resolve_changes`); deletes need only the ID. Changes apply under the volume's write lock (`Index::apply`:
   create, rename/move with size moved between folders, delete, size delta up the parent chain).
6. **Snapshots are written only when the index stops** (`--stop`/`quit`, a drive going away, log-off or shutdown) and right
   after a walk. A hidden top-level window (`GlazeIndex.Session`) gets `WM_ENDSESSION` and returns only after every drive has
   saved (in parallel). Dead entries are compacted in memory every 10 minutes. Writes go to `.tmp`, are flushed, then renamed.
   A crash or kill costs a walk at the next start. A lost journal position logs and walks again; other failures retry after
   5 s, 30 s, then 5 min.

**Quality of service** (`qos.rs`): Windows throttles a windowless background process on its own (EcoQoS: on a hybrid CPU,
efficient cores at a low clock) unless it counts as part of a foreground app. Started by the launcher, GlazeIndex counts as
part of the launcher; started by GlazeWM's `shell-exec`, it counts as part of GlazeWM, which never has a foreground window,
and searches took about twice as long. So at start the background process explicitly turns power throttling off
(`SetProcessInformation(ProcessPowerThrottling)`, execution speed controlled, not throttled), raises an inherited idle or
below-normal priority class to normal, and sets normal memory priority; the log says `quality of service: power throttling
off`. Searches and journal catch-up then run at full speed whoever started it. The walk threads opt back into EcoQoS for
the length of a walk (`qos::background_begin` / `background_end`, together with `THREAD_MODE_BACKGROUND_*`), so a first
walk stays light. The job GlazeWM's children run in only allows breakaway and sets no CPU, affinity or priority limits, so
the relaunch doesn't break away from it.

**Search** (`search.rs`): needs 3 letters unless a filter narrows it (`*.iso` alone lists every ISO, biggest first). Filters,
as request fields or inside the query text: `*.zip` / `ext:zip,rar`, `file:` / `folder:`, `in:D:\Mods` (`in:"D:\My Mods"`),
`sort:size` / `sort:modified`. Every word must be in the name or a folder above it, at least one in the name.
Score: exact name 1000, name start 800, word start 600, elsewhere 400; +100 when all words are in the name; with several
words, **+60 when they come in the typed order** (folders from the top, then the name; `dragon tooltips` for
`D:\Dragon Age Mods\Detailed Tooltips`) and **+40 more when, in the name, each follows the one before** with only
separators between (`tfs base` → `tfs-base.txt`); folders +100;
noisy places −350 (`node_modules`, `.git`, `AppData`, `__pycache__`, `site-packages`, `.cargo`, `.nuget`, `.npm`, … anywhere;
`Windows`, `ProgramData`, `Recovery`, … at the root; inherited by everything below); hidden/system −200; minus half the
name length and 4 per folder level. Parallel over all CPU threads. Returns the top N with path, name, folder flag, size
(folder total), modified time (Unix ms) and the matched word's position for highlighting. Never letter by letter
(measured as noise, see Measurements), also not for the launcher's loose `*` search: a leading `*` on a word is dropped
(`*base tfs` = `base tfs`; the launcher strips it anyway), while `*.zip` stays the extension filter.

A standalone path fragment such as `Projects\tools\setup` or `Projects/tools/setup` matches adjacent folders and a
name beginning with `setup`. A single leading slash anchors the first folder to its full name. Without it, the first
component can start partway through that folder's name. Spaces inside names stay literal.
With a trailing separator, the result is a folder. The scan checks the filename first and walks the parents of matching
entries before ranking them.

How a scan stays fast (2026-12-16): each query word is prepared once (`Needle`: lower-case bytes plus which bytes are
letters) and matched straight on the stored name, eight bytes at a time for its first letter; only names outside ASCII
are lower-cased into a copy first (the index keeps an `ASCII` flag per name, set again by `refresh` after every load).
With several words, which words each folder's path holds is worked out once per folder and query (`FolderWords`), not once
per entry that needs a word from a folder; paths deeper than 512 folders take the old route. The results are exactly the
old ones (`search_reference.rs` keeps the old search and a test compares both). On the work PC's C: (2.02 M entries),
in-process medians in ms, old → new on the same snapshot and load: `tfs base` 27 → 19, `tooltips` 16 → 10,
`glaze launcher` 25 → 14, `launcher search cs` 52 → 27, `program files microsoft` 45 → 23, `rep` 16 → 12,
`src/tools` 16 → 4 (a quiet moment: `tooltips` about 6, `launcher search cs` about 18).

Measured 2026-11-29 on a work PC (C: 349 GB used, NVMe, 8 walk threads): **walk 11.4 s for 1.28 M entries** (21–24 s on
later mornings), 85 MB index, 90 MB private memory, snapshot 72 MB saved in 80 ms; a restart loads it in under 0.1 s and
catches up from the journal. Create, write, rename and delete showed up within the 3 s checks.

Limits of running as the user:
- **Folders this user can't list are skipped** (592 on that PC: other users' profiles, `System Volume Information`,
  protected Windows folders), so folder totals under-count: C:\ added up to 283 GB of 349 GB used. The space map should
  show the difference as "not readable". Changes inside such folders aren't seen either.
- Junctions, symbolic links and mount points are listed but not followed. Cloud placeholder folders (OneDrive) are walked;
  listing one may make the sync client fetch its file list.
- A file with several hard links is indexed under the first name the walk meets; a later change may show it under the name
  `OpenFileById` returns.
- It can't turn on a missing USN journal (needs admin once, see above).

## Moving from the service (once, on a PC that ran the GlazeIndex service)

Before 2026-12-02 GlazeIndex could run as a LocalSystem Windows service that read the MFT. The service mode was removed (one
mode to build and keep working; it couldn't run on a PC without admin). On a PC that has the service:

1. From an admin PowerShell: `Stop-Service GlazeIndex; sc.exe delete GlazeIndex; Remove-Item -Recurse "$env:ProgramFiles\GlazeIndex"`.
   While the old service runs, the new GlazeIndex refuses to start (it doesn't own the pipe) and logs why.
2. Put the new `GlazeIndex.exe` in `%LOCALAPPDATA%\Programs\GlazeIndex\` (or next to the launcher). The launcher starts it,
   or run `GlazeIndex.exe --user`.
3. Its first start **imports the service's settings** from `%ProgramData%\GlazeIndex\settings.json` (drives, excluded
   folders, demoted names, hidden files), then walks each turned-on drive once. After that, delete
   `%ProgramData%\GlazeIndex` from an admin terminal (its snapshots list every file name on the drives).
4. Expect: the first index is a walk, slower than the MFT read (seconds per drive instead of about 1 s); folders the user
   can't read aren't counted; journals the service created (D, E) stay and keep working.

## Settings

`settings.json` (`settings.rs`), written by GlazeIndex. Clients change it through the pipe; each change is logged with the
Windows user and program (`settings changed by PC\user via GlazeLauncher.exe (pid N): excluded + D:\Private`). Changes run
one at a time (`Engine::change_settings`) and the file is flushed to disk before it replaces the old one.

| Key | Meaning | Default |
|---|---|---|
| `drives` | `[{serial, label, enabled}]`: drives to index, by volume serial (the label is the last-seen letter) | none: **opt-in**, the user's choice. An upgrade keeps the drives that had snapshots |
| `excluded` | Folders whose contents never show in search or the space map; their size still counts in their parents | `[]` |
| `demoted` | Folder names that push everything under them down in search, anywhere | `node_modules`, `.git`, `AppData`, `__pycache__`, `site-packages`, `.cargo`, `.nuget`, `.npm`, … |
| `demoted_at_root` | The same, only directly under a drive root | `Windows`, `ProgramData`, `Recovery`, `$WINDOWS.~BT`, … |
| `search_hidden` | Hidden and system entries show in search (pushed down) | `true` |

Changing exclusions or demoted names re-applies them to every index (about 90 ms for C); changing drives starts or stops
them. The file is read field by field: a wrong-typed value, a bad drive serial or a relative excluded path resets or drops
only that entry, the original is kept as `settings.json.bad-<unix ms>`, and the repaired file is saved. A file that isn't
JSON is left alone; until a setting is changed, defaults are used with the drives that have snapshots turned on, and the
first change keeps it as a `.bad-` copy before replacing it. The service era's `create_journals` key is ignored.

## Requests

One JSON object per line on `\\.\pipe\GlazeIndex`, one JSON reply (`"ok": true` or `"ok": false, "error"`), then the server
closes the connection (`api.rs`, `pipe.rs`). Items (files and folders) look like
`{"path","name","folder","size","files","modified","hidden","noisy","excluded"}`: `size` and `files` are a folder's totals,
`modified` is Unix ms. Paths are case-insensitive; `D:` or `D:\` is a drive's root.

| `op` | Fields | Reply |
|---|---|---|
| `ping` | | `version` |
| `quit` | | Saves and stops (`--stop`) |
| `status` | | `version`, `build`, `private_memory`, `min_query`, `settings_file`, `drives`: every fixed or removable drive with `drive`, `label`, `serial`, `file_system`, `removable`, `total`, `free`, `enabled`, `supported`, `reason`, `state` (`ready`, `scanning`, `off`, `error: …`, `not connected`), `entries`, `memory` |
| `settings` | | `settings` |
| `settings.set` | `settings`: the keys to replace (lists replaced whole) | the new `settings` |
| `drive` | `drive` (`"D:"`) or `serial`, `enabled` | the new `settings` |
| `exclude` | `path`, `excluded` (default true) | the new `settings` |
| `rescan` | `drive` | |
| `search` | `query`, `limit` (20), `kind` (`file`/`folder`), `ext` (`["zip"]`), `in` (a folder), `sort` (`score`/`size`/`modified`), `hidden` | `query`, `matches`, `ms`, `ready`, `effectiveSort` (`score`, `size` or `modified`: how `results` are sorted, after `sort:` in the text and "biggest first" for filters without words), `results`: items plus `score` and `highlight` `[start, length]` |
| `children` | `path`, `sort` (`size`/`name`/`modified`), `limit` (200), `offset` | `folder` (item), `count`, `offset`, `items` |
| `largest` | `path` (optional: all drives), `limit` (50) | `items`: the biggest files |
| `types` | `path` (optional), `limit` (50) | `size`, `files`, `types` (count), `items`: `{ext, size, files}` biggest first (`ext` "" = no extension) |
| `recent` | `path` (optional), `limit` (50), `since` (Unix ms), `noisy` (include noisy/hidden) | `items`: newest first; future dates are skipped |
| `stat` | `path` | `item` |

The older text lines `search<TAB>limit<TAB>text` (GlazeLauncher's) and `status` still work; the search line returns the same
reply as `search`, so typed filters work in the launcher too. Timings on this PC: `children D:\`, `largest C:\`, `types E:\`
and `recent` 12–18 ms including starting the CLI; searches 1–16 ms.

**Security**: GlazeIndex runs with the user's own rights, so it can't read anything the user couldn't; its data folder is in
the user's profile. The pipe admits SYSTEM and this user only, and one process owns the name (see How it runs).

**First run of the service on the home PC (2026-11-28, history):** created journals on D and E; read the MFT of D in 0.6 s,
E in 0.9 s, C (2.52 M entries) in 3.5 s; snapshots 31, 37 and 131 MB.

## Tests

Live, `installer\diagnostics\Smoke-Check.ps1` asks the running index for `--status` (every indexed drive ready), creates a
temp file and waits for `--search` and the launcher to find it, then deletes it and waits for it to leave the index
([installer/README.md](../installer/README.md#smoke-check)).

`cargo test` in `indexer/` (54 tests; no admin, no real drive changed): `Index::apply` (create, grow, rename, move of
files and folders, delete, changes outside the index, `\$Extend\$Deleted`), folder totals and flags, compaction, path
resolution; snapshot round trip, damaged files and names split inside a character; a file opened by ID (name, size, time); USN record parsing (nameless, other versions, bad lengths); folder
listing records (`.`/`..`, junctions not followed, flags, truncation) and the walk's assembly (hard links counted once);
search parsing, ranking, filters and path fragment matching; the fast search against the old one (`search_reference.rs`:
a generated two-drive index with mixed case, non-ASCII names, hidden, deleted and excluded entries and a 600-folder path,
about 2,000 searches; identical hits and match counts) and the word finder against `to_lowercase().find`; the `ASCII`
flag; settings normalization, field-by-field repair and unreadable files; 16 concurrent
settings changes; whether a snapshot fits the journal; the pipe (one owner, many requests, the name kept between
connections, its DACL read back, under a test name); log rotation; the sizes of the structs passed to Windows; quality of service (the process
reads back power throttling off, a walk thread EcoQoS and then automatic again, which priority classes are raised); which
drives start and stop when the drives change (`plan`), reading `WM_DEVICECHANGE` data, and a removal notice registered on
the system drive's root folder.

Search timings without touching the running index (`bench.rs`, ignored by default): copy a snapshot
(`%LOCALAPPDATA%\GlazeIndex\data\vol-<serial>.glix`) to a temp folder, set `GLAZEINDEX_BENCH=<folder>;<serial>;<letter>`
(optional `GLAZEINDEX_BENCH_RUNS`) and run `cargo test --release bench_snapshot -- --ignored --nocapture`. It prints the
median ms and match count per query. For an A/B, build the other version in its own worktree with the same file and
alternate the two test exes; the machine's load moves both by up to 2×, so compare runs taken back to back.

## How Everything-style indexing works

Background from the measuring probe (`index-probe.exe`, admin). GlazeIndex itself now walks folders instead of reading
the MFT; the journal and the in-memory design are the same.

1. **First index: read the MFT.** Opening `\\.\C:` (admin) and reading the `$MFT` file sequentially gives every file's name,
   parent, size, times and attributes in one pass, without walking folders. Records need the update-sequence fix-up;
   names come from `$FILE_NAME` (Win32 name preferred over the DOS short name), sizes from the unnamed `$DATA` attribute,
   extension records (base reference set) are merged into their base record.
2. **Changes: the USN change journal.** NTFS logs every create, delete, rename and write. A reader waits on
   `FSCTL_READ_USN_JOURNAL` (blocking, no polling) and remembers the last USN, so after a restart it replays only what
   changed. If the journal wrapped past that point (or its ID changed), the volume is rescanned.
3. **The index lives in memory** in flat arrays (packed names buffer, parent numbers, sizes, flags); a search is a parallel
   scan over all names. A snapshot file makes startup fast.

## Measurements (2026-11-28, home PC, MFT read with admin: 24 threads, NVMe drives)

| | C: | D: | E: |
|---|---|---|---|
| Used | 2.78 TB | 1.19 TB | 2.52 TB |
| MFT size | 2.5 GB | 0.9 GB | 0.8 GB |
| Entries (files + folders) | 2.52 M (2.05 M + 0.47 M) | 0.58 M | 0.72 M |
| MFT read + parse | 3.8 s (reads 2.5 s, 1.0 GB/s) | 1.2 s | 1.0 s |
| `FSCTL_ENUM_USN_DATA` (names only) | 7.2 s | – | – |
| Folder totals | 22 ms | 3 ms | 4 ms |
| Index memory | 127 MB (53 B/entry) | 32 MB | 36 MB |
| Snapshot save / load | 127 MB, 76 / 50 ms | 32 MB, 21 / 12 ms | 36 MB, 23 / 14 ms |
| USN journal | 32 MB max, oldest record ~12 h back | **not active** | **not active** |

- **Correctness:** the MFT read found the same entries as Windows' own enumeration (2,516,617 vs 2,516,576 on C), no unreadable
  records, and file sizes add up to the drive's used space (100%) on all three. A handful of orphans (3–15 per drive) attach
  to the root.
- **All three drives:** 3.8 M entries, 194 MB of index, 196 MB process private memory (peak 305 MB while scanning).
  Names average 23–26 bytes; the rest is about 28 bytes per entry (parent, size, modified time, flags, record map).
- **Search over all 3.8 M names takes 10–11 ms** (24 threads, lowercasing on the fly), even for a one-letter query with
  2.2 M matches. A pre-lowercased copy saves 3–4 ms and costs 101 MB: **not worth it.**
- **Loose subsequence matching is noise at this scale:** "tooltips" has 139 substring matches but 2,738 subsequence matches;
  "readme" 9,049 vs 64,154. File results need contiguous (substring / word-start) matching only.
- **Ranking needs more than name quality:** for "tooltips", exact folder names ranked first (good), but `node_modules`
  files came before mod folders like "Detailed Tooltips". Needs path penalties (`node_modules`, `AppData`, caches, `Windows`,
  hidden/system), folders before files, frecency of opened results, and a minimum query length (no files for 1–2 letters).
- **`FSCTL_ENUM_USN_DATA` is slower than reading the MFT (7.2 s vs 3.8 s) and has no sizes**, so the MFT read is the way.
- **Journal watching works:** 1,006 records in 20 s on C (about 50/s, mostly browser, Claude and temp files), each resolved to
  a full path through the record map, including folders created after the scan. Applying them is trivial work.
- **The C journal holds about 12 hours** at this activity level. After a longer outage the helper rescans C (about 4 s);
  that is cheap enough that the journal size can stay as Windows set it.
- **D and E had no journal** (journals are switched on by programs, not by file activity); the service now creates them.

## Decisions (with the user)

- **2026-12-02: GlazeIndex runs only as the user; the Windows service mode is removed.** One mode to build, test and keep
  working, and it runs where there's no admin. Accepted costs at home: a walk instead of the MFT read for the first index,
  folders the user can't read aren't counted, missing journals aren't created. The service's settings are imported once.
- **2026-12-02: snapshots only at stop and at log-off or shutdown**, no periodic saves (a crash costs a walk).

The decisions below are from 2026-11-28, when it was a service; the ones about the service no longer apply.


- **A Windows service** (LocalSystem, installed once from an admin terminal), not an elevated logon task. Separate from the
  Zebar collector, which must stay small.
- **About 200 MB resident for C, D and E is acceptable**, modified times included (for recent files and sorting later).
- **Search runs in the service**; the launcher gets the top 12 and ranks them below name matches of apps.
- **Drives are opt-in** (the user's choice, 2026-11-28): nothing is indexed until a drive is turned on, also on other PCs;
  USB NTFS drives can be turned on too. Here C, D and E are on (kept from their snapshots on upgrade); F and H (USB, NTFS)
  are off; G is exFAT (unsupported).
- **Excluding a folder hides it, keeps its size** (the user's choice): no search results or space-map listing inside it, but
  its total still counts in its parents, so drive totals stay right.
- **Any logged-in user may change settings** (the user's choice); every change is logged with the user and program.
- **Endpoints wanted now** (the user's choice): space map, largest files, file types, recent files, search filters.
- **Works on any PC, not just this one.** Drives are found at runtime (fixed and removable) and keyed
  by volume serial, not drive letter. A missing journal is created by the service itself: `FSCTL_QUERY_USN_JOURNAL` returns
  `ERROR_JOURNAL_NOT_ACTIVE` (1179) → `FSCTL_CREATE_USN_JOURNAL` (32 MB maximum, 8 MB allocation delta, like Windows' default
  on C). It never changes an existing journal's size. Journals aren't created by file activity; Windows only turns one on for
  the system drive, other tools (Everything, backup software, Windows Search) turn them on elsewhere. Wait and retry on
  `ERROR_JOURNAL_DELETE_IN_PROGRESS` (1178). Creating them is **on by default, without a prompt** (the user's decision); each
  creation is logged with its undo (`fsutil usn deletejournal /d D:`). The `create_journals` setting turns it off.

## Known issues

- **Power throttling is off for the whole process** (on purpose, see Quality of service): a burst of journal changes is
  also handled at full speed, even on battery. Only walks opt back into EcoQoS.
- The disabled service registration and its data remain in place for rollback.
- **Only NTFS.** exFAT/FAT drives (no journal) and ReFS, including Windows 11 Dev Drives, are skipped. The folder walk would
  work there; changes would need `ReadDirectoryChangesW`.
- **Folders the user can't list are missing** and their sizes aren't counted (see "Limits of running as the user").
- **A crash or kill costs a walk** at the next start (snapshots are only written at stop, log-off and shutdown; the user's
  choice). A log-off the session window doesn't hear in time (Windows gives it about 5 s before it may end the process)
  would do the same.
- **Drives added or removed while it runs** follow Windows' device broadcasts (see How it runs). A change Windows
  doesn't broadcast (reformatting a drive in place to or from NTFS) is picked up at the next settings change or start.
  Not yet checked with a real USB drive (backlog, Check by hand).
- **`status` and drive changes touch every drive** (volume information, free space), which can wake a sleeping USB disk.
  `status` no longer tells USB drives apart (the bus query needs admin).
- **Two users on one PC:** the pipe name is machine-wide, so only the first user's GlazeIndex runs; the second one's refuses
  and logs why. A per-session pipe name would fix it.
- **Excluding a folder that doesn't exist yet** works once it's created (checked on create), but a folder renamed *to* an
  excluded path's name is only caught at the next rescan or settings change.
- **Without a journal** the drive errors (naming the `fsutil` command) and retries every 5 minutes instead of falling back
  to walks.
- **Moving a folder into or out of a noisy place** doesn't update its descendants' noisy flag until the next rescan.
- **Hard links:** one name per file (C has 234 k extra hard-link names, mostly the Windows component store).
- Alternate data streams are not counted in sizes.
- **Pipe squatting:** the launcher trusts whoever serves `\\.\pipe\GlazeIndex`. Another user or a remote machine can't
  serve or open it (first instance claimed, DACL of SYSTEM and this user, remote clients rejected; checked 2026-12-08), but
  a program running as this user can: create the name first while GlazeIndex isn't running, or add its own instance while
  it is (this user's access includes creating instances, and as the owner it could change the DACL anyway), and feed fake
  results (no privilege gain). The launcher checking the server's process path closes it (backlog).
- **Path lookups scan the whole index** (`Index::resolve` and `children`, a few ms each on C); fine for the launcher, the
  space map may want a child index.
- **Path fragments need adjacent folders.** Use space-separated search words when the folders may have other folders
  between them. Drive-letter paths and UNC paths use the launcher's typed-path search.
- Several drives walk at once, so memory peaks above the steady state while walking.
- **First build: Vec doubling.** Right after a scan every array was exactly full, so the first journal change doubled them
  (C: 160 → 245 MB, later 286 MB). Fixed (growth by about 3%): after the reinstall C is 153 MB, the process 234 MB.
- **First build: stop hung.** The journal read waits for a change no matter what timeout is passed, so on a quiet drive the
  worker never noticed the stop and `--install` gave up after 60 s (the service stopped once a folder was created and
  deleted on D and E). Fixed: shutdown cancels the blocked reads with `CancelSynchronousIo` (checked: the 11:53 install stopped the 11:30 build in a second). `--install` also waits for a stop already in progress (error 1061) and ends a service that hangs for 20 s, which got the 11:04 build out (checked).
- **First build: `--install` from the installed copy** silently restarted the old version (copying a file onto itself was
  skipped), so the first fix round never got installed. Fixed: it refuses and names the build folder.
- **First build: pipe close.** The server ended connections with `DisconnectNamedPipe`, which Rust clients read as error 233
  instead of end of data (.NET treats it as the end). Fixed (it closes the handle); `--status` and `--search` work (checked).

## Backups

- At home, `GlazeIndex.exe.before-office-20261217-20261219-093834` holds the executable before the faster search.
- `%LOCALAPPDATA%\Programs\GlazeIndex\GlazeIndex.exe.before-index-perf-20261216-112451`: the work PC's exe before the
  faster search (2026-12-16).
- `%LOCALAPPDATA%\Programs\GlazeIndex\GlazeIndex.exe.before-roadmap-fixes-20261212-105104`: the work PC's exe before
  `effectiveSort` (2026-12-12).
- At home, `GlazeIndex.exe.before-leading-separator-20261211-140347` holds the executable before the leading-slash fix.
- At home, the executable before partial-path search is `GlazeIndex.exe.before-partial-path-20261211-132706` next to the
  installed executable.
- At home, `GlazeIndex.exe` and the index `settings.json` were copied next to their originals with the suffix
  `.before-settings-search-20261209-212547`.
- `%LOCALAPPDATA%\Programs\GlazeIndex\GlazeIndex.exe.before-index-qos-20261207-224937`: the work PC's exe before power
  throttling was turned off at start (2026-12-07).
- `%LOCALAPPDATA%\GlazeIndex\settings.json.before-qos-ab-20261207-222605`: the work PC's settings before the
  quality-of-service A/B, which stopped and restarted the index several times (2026-12-07).
- `%LOCALAPPDATA%\Programs\GlazeIndex\GlazeIndex.exe.before-fuzzy-20261207-102724`: the work PC's exe before the typed-order
  bonus (2026-12-07).
- The previous GlazeIndex executable under `%ProgramFiles%\GlazeIndex` and settings and snapshots under
  `%ProgramData%\GlazeIndex` were retained. Its previous startup mode was Automatic (Delayed Start).

## Change log

Newest first.

### 2026-12-19
- **Deployed the faster search at home.** All 54 tests passed. C:, D: and E: loaded their old snapshots and were ready, and
  a new test file appeared in the index and the launcher and left again. Search times weren't measured at home.

### 2026-12-16
- **Faster search, same results** (performance check 2026-12-14, fix 5). The check found live searches 1.7–2.5× the
  2026-12-07 numbers. An A/B on one copy of the live snapshot (2.02 M entries) showed the 2026-12-12 changes
  (partial-path search, `effectiveSort`) cost nothing: the pre-sync build (`5d72fec`) and `main` were within noise with
  the same match counts. The rest is the 48 % bigger index and the machine's load. Measured where the time went
  (`launcher search cs`, about 51 ms then): reading the names about 4 ms, lower-casing a copy of each 3.5 ms, `str::find`
  about 8 ms per word (it builds its searcher on every call), and 17 ms walking and lower-casing the whole path of the
  183 k entries that had only some of the words. Fixes in `search.rs`: `Needle` (each word prepared once, matched on the
  stored name with ASCII case folding, its first byte looked for eight at a time), the name is copied and lower-cased only
  when it isn't ASCII (new `ASCII` flag in `index.rs`, kept by `push` and `set_name`, set again by `refresh`; an older
  snapshot just gets it on load, an older build ignores it), and `FolderWords` (per query and folder, which words the path
  holds, in a lazily filled table of atomics; 4 bytes per entry while a multi-word search runs). Old → new on the same
  snapshot, back to back (medians in ms): `tfs base` 27 → 19, `tooltips` 16 → 10, `glaze launcher` 25 → 14,
  `launcher search cs` 52 → 27, `program files microsoft` 45 → 23, `rep` 16 → 12, `src/tools` 16 → 4. Results identical:
  `search_reference.rs` keeps the old search, and a test compares both over about 2,000 searches on a generated index;
  it fails on purpose-made bugs (the 512-folder limit, skipping lower-casing). New `bench.rs` (ignored) for timings
  on a snapshot copy. 54 tests pass, clippy clean, `Cargo.lock` unchanged.
- **Deployed on the work PC** (stopped, backed up, started through `glazewm command shell-exec`; the log says `power
  throttling off`, C: ready with 2.04 M entries). Live server medians over the pipe (7 runs), against the 2026-12-14 check
  on the old exe: `tfs base` 22.0 → 15.6, `base tfs` 20.2 → 14.4, `tooltips` 14.3 → 7.9, `glaze launcher` 19.3 → 11.4,
  `launcher search cs` 50.7 → 19.7, `program files microsoft` 39.5 → 17.8, `rep` 14.3 → 9.5; `src/tools` and
  `launcher\search` 4.4. A different moment than the check, so the load differs; the snapshot A/B above is the fair
  comparison. The launcher's Files search (`?report`) showed the folders with the right highlights.

### 2026-12-12
- **A search reply says how it's sorted.** `indexer/src/search.rs` (`Request::effective_sort`, also used by the search
  itself) and `api.rs` add `effectiveSort` (`score`, `size`, `modified`) to every search reply, on the JSON request and the
  launcher's tab-separated line, so the launcher keeps the size or date order instead of ranking those hits again
  (roadmap R3, see [launcher.md](launcher.md#change-log)). An older launcher ignores the field; the launcher handles an
  older GlazeIndex without it by the same rule. All 51 tests passed (one new), clippy clean, `Cargo.lock` unchanged.

### 2026-12-11
- **Accepted a single leading slash in a path fragment.** `indexer/src/search.rs` treats it as a folder boundary while
  preserving UNC syntax. All 50 tests passed, and the exact reported query returned the target in live All and Files.
- **Search by partial path.** `indexer/src/search.rs` matches slash-separated fragments against consecutive parent
  folders and the start of the file name. The locked Release build and all 50 tests passed. The updated live index
  returned the intended file for the original pasted fragment, and the launcher showed it in All and Files.

### 2026-12-09
- **Deployed the office indexer at home.** The locked Release build and all 48 tests passed. C:, D:, and E: were ready,
  and a new test file appeared in the index and launcher results before deletion removed it from the index. Drive
  hot-plug remains on the manual checklist.

### 2026-12-08 (hardening)
- **`// SAFETY:` notes** (backlog item). Every `unsafe` block and `unsafe impl` in GlazeIndex (not the probe) says why
  it's sound, and `clippy::undocumented_unsafe_blocks` now warns on a new one (`main.rs`). Argument-free Win32 calls are
  declared `safe fn` (`GetLastError`, `GetLogicalDrives`, `GetCurrentProcess`, `GetCurrentThread`), and cancelling a
  worker's blocked read is one safe wrapper (`win::cancel_blocking_io`). The review fixed four things: a snapshot whose
  name offsets split a UTF-8 character is refused (`Index::name` reads names unchecked; before, only the whole buffer was
  checked); the snapshot's byte views take only plain integers (`snapshot::Plain`); `info_of` and `pipe_client` pass
  Windows 8-byte-aligned buffers (they used byte arrays). New tests: names split inside a character, and a file opened
  by ID giving its name, size and time.
- **The pipe's security checked** (backlog item "Verify the pipe's server", GlazeIndex half). Already in place: the name
  is claimed with `FILE_FLAG_FIRST_PIPE_INSTANCE` before anything loads, the DACL is protected and admits only SYSTEM and
  this user, remote clients are rejected. New test reading the DACL back from a live pipe (`pipe.rs`, `win::dacl_text`).
  No code change. The launcher half (checking the server's process path) is in the backlog for the launcher batch; the
  pipe-squatting known issue now says what a same-user program can still do.
- **Drives added or removed while it runs** (backlog item). The session window (`run.rs`, now created before the engine)
  handles `WM_DEVICECHANGE`; a `drives` thread waits for a quiet second and checks the drives again (`engine.rs`:
  `plan` decides what starts and stops; `volumes::letters` is the cheap drive-letter check for device changes that
  aren't volume broadcasts). New: a drive under a new letter restarts there, and each worker registers its drive's
  handle for removal notices (`win::DeviceNotify`), so a safe eject saves and lets go of the drive instead of being
  refused. Tests: `plan` (new, gone, moved, turned off, `subst` duplicates, a drive being removed), reading the device
  events, and the registration on a root folder handle. Not checked with a real USB drive yet.
- **A thread that can't start no longer ends the process** (backlog item). A drive whose worker thread can't start is
  logged and left off until the next settings or drive change (`engine.rs`); without the pipe server thread GlazeIndex
  stops its drives and exits with an error in the log (`run.rs`); a walk runs with the threads it got, and fails (then
  retries) only with none (`walk.rs`). Not unit-tested: a thread start can't be made to fail without hooks in the code.

### 2026-12-07 (platform polish)
- **Version and provenance:** `--version`, the start log line, `status` and `ping` say the release and commit
  (`GLAZE_RELEASE` and `GLAZE_COMMIT`, set by `installer\Build-Release.ps1`; a plain build shows the crate version).
  `main.rs`, `run.rs`, `engine.rs`, `api.rs`.
- **Smaller fixes from the review:** the walk threads' priority and EcoQoS calls report their first failure in the log
  instead of ignoring it (`qos.rs`); turning a drive off says whether its snapshot could be deleted (`engine.rs`);
  `win.rs` no longer hides unused declarations (`dead_code`), and the unused ones are gone. New tests for the request
  layer (`api.rs`: bad JSON, missing and unknown `op`, an unknown setting, an unindexed drive, `ping` and the launcher's
  old text form). `cargo test`: 39 pass, no warnings.
- **Installed every time:** the offline installer now always installs GlazeIndex; the wizard's indexing answer only turns
  on the system drive and the launcher's autostart (`installer/README.md`).
- Left for later (backlog): the probe out of the default build, the service-mode leftovers, `// SAFETY:` notes, thread
  spawns that `expect`, and splitting this doc.

### 2026-12-07
- **Fixed: slower when started by GlazeWM** (backlog bug). Cause: Windows' automatic power throttling (EcoQoS) on a
  windowless background process that counts as part of GlazeWM (never foreground); on the work PC's hybrid CPU (Core
  Ultra 7 255H) that means efficient cores at a low clock. Not the priority (Normal both ways), the I/O or memory priority
  (normal both ways), or the job (GlazeWM's children are in a job that only allows breakaway, with no CPU, affinity or
  priority limits). Shown on the running GlazeWM-started index by setting its state from outside (median ms, 15 runs;
  `tfs base` / `tooltips` / `glaze launcher` / `program files microsoft`): automatic 22.3 / 15.4 / 20.5 / 51.6, power
  throttling off 11.9 / 8.0 / 11.9 / 27.9, EcoQoS forced 21.2 / 12.1 / 20.2 / 49.7. Fix: new `qos.rs`; the background
  process turns power throttling off at start, raises an inherited idle or below-normal priority class, sets normal memory
  priority and logs it (`run.rs`); the walk threads opt back into EcoQoS during a walk (`walk.rs`, `engine.rs`, via
  `qos::background_begin` / `background_end`); new declarations in `win.rs`. A/B after, old and new exe each started by
  `glazewm command shell-exec`, alternating, 6 pairs on a busy machine: the new one was faster in every pair, e.g.
  `tooltips` 12.6 → 6.6, 15.6 → 7.2, 14.2 → 9.3, and `program files microsoft` 45.6 → 24.6, 52.1 → 26.1, 66.7 → 36.5. Tests:
  `full_speed_turns_power_throttling_off_for_the_process`, `background_threads_opt_back_into_ecoqos_and_out_again`,
  `only_an_idle_or_below_normal_class_is_raised`; all 37 pass. The launcher got the same opt-out (docs/launcher.md).
  Deployed on the work PC and started through `glazewm shell-exec` (the log says `quality of service: power throttling
  off`); deployed against the old exe, both started that way, 3 rounds: `tooltips` 7.2 / 7.5 / 6.3 against 12.4 / 12.8 /
  11.2, `program files microsoft` 24.5 / 23.6 / 22.1 against 47.0 / 46.1 / 50.2, as fast as a launcher start.
- **The typed order ranks higher** (`search.rs`, part of the launcher's fuzzy search work, user request). `Request` keeps
  the words in the typed order next to the longest-first list; `order_bonus` adds 60 when the words come in that order
  (folders from the top, then the name) and 40 more when they're next to each other in the name; computed only for
  entries that already match, before the top-N cut-off. `parse` drops a leading `*` on a word (the launcher's loose
  prefix). Still no subsequence matching. Tests: `words_in_the_typed_order_rank_higher`,
  `the_order_bonus_counts_folders_from_the_top`, and the `*` cases in `parse_reads_filters_out_of_the_text`; all 34 pass.
  Timings on a work PC's live index (1.34 M entries, `--search`, medians in ms, before → after, both started by the
  launcher): `tfs base` 11.3 → 11.9, `base tfs` 11.3 → 11.5, `tooltips` 7.2 → 7.6, `glaze launcher` (1,836 matches)
  10.2 → 11.2, `launcher search cs` 19.1 → 20.3, `program files microsoft` (43,203 matches) 21.9 → 24.3. An A/B of the
  old and new exe started the same way, back to back, was within noise on every query (the bonus is only worked out for
  a hit that could still make the top N). Found on the way: started with `glazewm command shell-exec`, either exe
  searched about twice as slowly (`tooltips` 12 ms, `program files microsoft` 40 ms) as when the launcher started it; see
  Known issues.

### 2026-12-04
- **Migrated the home GlazeIndex** to `%LOCALAPPDATA%\Programs\GlazeIndex\GlazeIndex.exe`. The Release build and all
  32 tests passed. Stopped and disabled the old service, retained its files, and verified the settings import and a
  live search. First walks took 77.4 s on C:, 0.82 s on D:, and 2.26 s on E:.

### 2026-12-02
- **Review fixes; the Windows service mode is removed** (the user's decision). Commits:
  - *Per-user only*: `--service`, `--install`, `--uninstall`, `--console`, the service and install code, the MFT read, the
    privileged journal read, journal creation (`create_journals`), SeBackupPrivilege and the bus query (`status.usb`) are
    gone; `service.rs` became `run.rs`. The first start imports the old service's settings (see "Moving from the service").
  - *Tests*: 32 unit tests (see Tests); the folder-listing parser and the walk's assembly were split out for them, and the
    parser checks a record's bounds before reading its name.
  - *One owner for the pipe*: claimed with `FILE_FLAG_FIRST_PIPE_INSTANCE` before loading or walking; the next instance is
    created before a connected one is handed off. Before, a second GlazeIndex just added instances, so requests alternated
    between two indexes. `--user` says what happened (exit codes 3 and 4 of the background process). The log rotates
    while running.
  - *Snapshots at stop and log-off*: no more 10-minute rewrites (about 80 MB each, 4 GB a day on the work PC); a hidden
    window saves on `WM_ENDSESSION` (before, log-off killed the process without a save, and twice the next start walked
    C: again). Drives stop in parallel; an unplugged drive saves; the log says why a snapshot isn't used.
  - *Settings*: one change at a time, flushed before the rename, repaired field by field with a `.bad-` copy.
  The launcher no longer checks for an installed service (`IndexStarter`).
  Deployed on the work PC (per-user install) and checked live: the old build saved on `--stop`; the new one, started
  through GlazeWM's `shell-exec`, loaded the snapshot (1.33 M entries) in 0.1 s; a new file, its rename and its delete
  showed up in `--search` within 3 s; a second `--user` said it was already running; `WM_QUERYENDSESSION` answered yes and
  `WM_ENDSESSION` returned after the save (236 ms, then the process exited); restarted, it loaded that snapshot; the
  launcher's file search showed `docs\indexer.md` at its new size. The home PC still runs the service: see the backlog
  item "Move the home PC off the service".

### 2026-11-29
- **Added the per-user mode (no admin)**: `--user`, `--user-console`, `--stop`; see "Per-user mode (no admin)". New
  `walk.rs` (parallel folder walk with file IDs), `Volume::open_unprivileged` and `file_details` (name by ID) in
  `ntfs.rs`, `engine::Mode`, the unprivileged journal read, a per-user pipe ACL, and `"mode"` in `status`. The service
  path is unchanged.

### 2026-11-28
- **Files under `\$Extend` no longer show up at the drive root.** NTFS moves a file that is deleted while still open into
  `\$Extend\$Deleted` under a hex name (`0005000000276C8628591B6B`). The scan skipped only `$Extend`'s direct children and
  the journal fell back to the root for unknown parents, so `recent` listed these as `C:\<hex>`. `ntfs.rs` now skips
  everything under `$Extend`; `index.rs` drops a change whose parent isn't indexed and removes an entry moved there. The
  11:55 build (future dates in `recent`, real case for `exclude`) was installed and checked at 15:16. This fix was installed
  at 15:19; a `--rescan C:` (3.8 s) cleared the 13 entries already in the snapshot, and `recent` and the C:\ listing
  showed no hex names afterwards.
- **Settings and the space-map backend.** New `settings.rs` (`settings.json`: opt-in drives by serial, excluded folders,
  demoted names, `search_hidden`, `create_journals`; first start keeps drives with snapshots), `api.rs` (JSON requests:
  status, settings, settings.set, drive, exclude, rescan, search with filters, children, largest, types, recent, stat; the
  old text lines still work), `query.rs` (the listing requests). `index.rs`: per-folder file counts, the `EXCLUDED` flag,
  rules from the settings, path lookup, children. `engine.rs`: workers start and stop with the settings, rescan,
  status of every drive. `volumes.rs`: every fixed or removable drive with label, file system, bus and space. Settings
  changes are logged with the user and program (`win::pipe_client`). CLI shortcuts for each request. `json.rs` removed
  (serde). Checked through the pipe: migration kept C, D, E; children, largest, types, recent, filters, exclude and
  un-exclude, drive off and on (E rescanned in 0.9 s), rescan D (0.6 s), error replies; the launcher's typed filters
  (`tooltips *.zip`). Then fixed `recent` listing files with future dates first, and `exclude` storing the typed case.
- **Built and installed GlazeIndex** (the service: `main.rs`, `engine.rs`, `ntfs.rs`, `index.rs`, `search.rs`,
  `snapshot.rs`, `pipe.rs`, `service.rs`, `volumes.rs`, `log.rs`, `json.rs`, `win.rs`). The user installed it; it created
  journals on D and E and scanned all three drives in 3.5 s. Live create, grow, rename and delete were checked through the
  pipe. Then fixed the Vec doubling, the pipe close, the hanging stop and three `--install` problems (run from the installed copy, a stop already in progress, a hung old service); the user installed the 11:30 build, which loaded all three snapshots in 60 ms. Launcher side: see `docs/launcher.md`.
- **Added the measuring probe** (`indexer/`, `index-probe.exe`) and ran it elevated on C, D and E. Results above. Found that
  D and E have no USN journal. No service, client or launcher changes yet.
