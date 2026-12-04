# Backlog: ideas and bugs

Feature ideas and bug reports with their status. Pick work from here; one item (or one small group)
per session. When you finish one, set its status and add the change to the area doc's change log.

**Status:** `idea` (needs a design discussion with the user first) · `ready` (design agreed, can be built) ·
`in progress` · `done` (date, then remove it after a while) · `bug` (confirmed or reported problem) · `verify` (built, not yet checked).
**Size:** S (an hour or two), M (one session), L (several sessions or a new component).

## Launcher

Architecture note: many of the ideas below are "do something else with this result". Build those on one
**result actions** mechanism (below) instead of adding a new key combination per feature, and keep each
source of results as its own provider. The launcher should stay a thin core (query, ranking, UI, actions)
with providers and actions around it.

### Foundations

- **Launcher tests** · `done` 2026-11-30 (for the move of the older launcher's features). `launcher.Tests/` pins
  today's matching, ranking, sections, home screen, aliases, workspace groups, action shortcuts and settings
  (`dotnet test launcher.Tests`; see `docs/launcher.md`, Tests). Each ported feature adds its own tests.
- **Open through GlazeWM (binding-mode signal)** · `done` 2026-11-30, `verify` live (moved from the older launcher).
  `glazeSignalMode` (Settings › General) and `--ensure`; GlazeWM can own the launcher key without a process start per
  press, with the launcher's own hotkey as the fallback. Needs the user's GlazeWM keybinding (`docs/launcher.md`, Using
  it); to check: focus when opened from the event, the cold start, the supervisor edge case in Known issues.
- **English keyboard while open** · `done` 2026-11-30, `verify` live (moved from the older launcher; user decision:
  on by default). `switchToEnglish` (Settings › General); the previous language comes back on close.
- **Tab badge** · `done` 2026-11-30, `verify` live (moved from the older launcher). Browser tab rows: tab glyph with the
  browser's icon on a small steel chip at its corner. Generic (`ResultItem.SourceIconPath`), ready for Explorer tabs.
- **Refined Steel look** · `done` 2026-11-29 (user's choice). Steel palette shared with the bar, cut-corner window and
  rows, bold accent match text, springy selection bar, "↵ what Enter does" hint on the selected row, settings window
  restyled. See `docs/launcher.md`. `verify` at 125/150 % scaling and across monitors.
- **Result actions** · `done` 2026-11-27. Ctrl+K (or → at the end of the query) opens the selected result's actions in
  place of the results, filterable by typing, with submenus; Enter runs the default. Providers build `ResultAction`s on
  demand, with shared sets in `ResultActions.cs`; Ctrl+Enter, Shift, Ctrl+1…9 and `@N` are ordinary actions with
  shortcuts. See `docs/launcher.md` (Result actions). Not yet checked with the real keyboard and mouse (only through the pipe).
- **↑ ↓ wrap around in the lists** · `done` 2026-11-28 (user request). ↑ on the top row goes to the last and ↓ on the last
  to the top, also with Tab and in the Ctrl+K list; Page Up / Page Down stop at the ends. Checked through the pipe.
- **Launcher supervisor: come back after a crash** · `done` 2026-11-27 (all three layers below).
  Layers, cheapest first:
  1. `done` 2026-11-27. In the launcher: log UI-thread errors and keep running; on a background crash or a burst of UI
     errors, start a replacement before exiting (not within the first 60 s). Covers managed .NET crashes.
  2. `done` 2026-11-27. `RegisterApplicationRestart` for native crashes and hangs. **No effect on this PC**, because Windows
     Error Reporting is disabled here; it only helps where it's on.
  3. `done` 2026-11-27, as a **watcher** (`supervisor/`, see `docs/launcher.md`): restarts after any crash or kill, ends and
     restarts a hung launcher (Windows' "not responding" for three checks 2 s apart). The hotkeys stayed in the launcher; the
     design below, where the supervisor owns them and replays a key, was considered and not built. Original idea:
     A tiny native supervisor (Rust, like the collector, about 1–2 MB). GlazeWM starts it instead of the launcher. It owns the
     global hotkeys (Alt+Space, Alt+1…9) and forwards each press over the existing pipe. It starts the launcher itself (detached,
     no inherited handles) and waits on its process handle, so it uses no CPU and restarts the launcher the moment it exits.
     On a key press it expects a reply within about 300 ms. If the launcher is gone or hung, it kills or starts it and replays
     the key once the pipe is up, so the press isn't lost. An intentional Quit (exit code 0) isn't restarted until the next
     key press. Repeated crashes back off instead of looping.
  The launcher keeps registering its own hotkey when it runs without the supervisor (development, or people who don't want it).
  Considered, not recommended: binding Alt+Space in GlazeWM to `shell-exec GlazeLauncher.exe --toggle`. It starts a .NET process on every press,
  which adds noticeable delay, and it only works while GlazeWM runs.
- **Launcher settings file** · `done` 2026-11-27. `%LOCALAPPDATA%\GlazeLauncher\settings.json` with
  `version`, `hotkey`, `aliases` and `indexedFolders` (`Settings.cs`). Loaded at start, reloaded on hand edits, saved
  atomically. Aliases use it, since 2026-11-30 the hotkey, and since 2026-11-30 the shortcut folders (`indexedFolders`).
- **Window backend without GlazeWM** · `idea` · M. The launcher already starts and finds apps without GlazeWM.
  Put window listing and focusing behind one interface with two backends: GlazeWM IPC, and plain Win32
  (enumerate top-level windows, restore if minimized, bring to front). Decide per feature what it means
  without workspaces (for example, `@N` and GlazeWM commands hidden; focusing an open window restores it).
  Useful for people who don't run GlazeWM.

### Navigation, scopes and settings (proposal 2026-11-28, from the user's notes; decisions open)

The user's concern: there are already many providers and no quick way to narrow to one, and the shell rows clutter Ctrl+K.
Their PowerToys experience: prefixes (`>` …) are fast but easy to forget, so a query without one should still show
everything, perhaps a few from each provider, and a legend of the prefixes should always be visible.

How other launchers handle it (from what's known of them, not re-checked against their latest versions):
PowerToys Run and Flow Launcher use one-character action keywords per plugin (`<` windows, `?` files, `=` calculator,
`>` shell); each plugin is either in the global results or keyword-only. PowerToys Command Palette, Raycast and Alfred
keep the root search mixed and open a command into its own page with its own filter (Raycast and Alfred show sections,
Alfred browses folders with → and goes back with ←). Fluent Search and Windows Start show scope tabs you switch with the
keyboard. VS Code's quick open lists every prefix when you type `?`.

- **Ctrl+J / Ctrl+N down, Ctrl+P up** · `done` 2026-11-30, `verify` with the real keyboard (moved from the older
  launcher; user decision: Ctrl+K keeps opening the actions). `navigation.emacsKeys` (on; Settings › General). Results,
  browsing and the Ctrl+K list; no existing binding used these chords. See `launcher.md` (Using it).
- **Sections in the mixed results** · `done` 2026-11-28, `verify` with the real keyboard (see `launcher.md`, Using it). The proposal was: No prefix = everything, as now, but grouped: a top hit, then a section per
  provider with a cap (about 5 windows, 4 apps, 3 tabs, 5 files and folders, 3 commands) and a "Show all 248 files ›" row
  that opens that scope. Enter on the top hit stays one keystroke.
- **Tabs: drop loose matches** · `done` 2026-11-28 (All scope only; `^` and `<` still list them below better matches). With sections, browser tabs that match only as a scattered subsequence show
  up as noise (`chrome` lists "ACCIDENTALLY Expose Their Own Crimes" by single letters). Require substring or better for
  tabs, at least in the All scope.
- **Scope chips with prefixes** · `done` 2026-11-28, `verify` with the real keyboard and mouse (user request; prefixes as
  proposed below: `.` apps, `<` windows and tabs, `?` files, `>` commands; `^` tabs, added at the user's request). The proposal was: A strip under the search box: All · Apps · Windows · Tabs · Files · Folders ·
  Commands, each with its prefix in dim text, so it is the always-visible legend. Ctrl+Tab / Ctrl+Shift+Tab switch scope;
  typing a prefix at the start switches too and becomes the chip (it leaves the text box). Prefix characters to agree:
  avoid `@` (workspaces), `\` `:` `%` `~` (paths, planned); for example `>` commands, `<` windows, `/` files and folders.
  2026-11-28, the user asked for PowerToys Run's keywords where they fit (its docs, checked that day: `<` Window Walker,
  `.` Program, `?` Windows search, `>` Shell, `=` Calculator, `??` web search, `$` Windows settings, `!!` history, `@`
  PowerToys, `:` registry, `//` URI, `_` Terminal profiles, `{` VS Code workspaces). Proposed mapping: `<` open windows and
  browser tabs, `.` apps, `?` files and folders, `>` launcher and GlazeWM commands (PowerToys runs a shell command there;
  ours are commands, as in VS Code's palette). Keep `@N` for workspaces. Reserve `=` `??` `$` `!!` `_` `{` for the providers
  they mean in PowerToys, if we add them. A prefix becomes the chip at once; Backspace on an empty box removes the chip, so
  a name starting with `.` or `?` can still be typed after it.
- **Folder browsing** · `done` 2026-11-28, confirmed by the user (user request; see `launcher.md`, Using it).
  Built as proposed, with name as the default sort; Ctrl+Shift+S reverses the order (user request). Ideas left: remember the last sort, show hidden items on request,
  browse a typed path (`D:\Ga` → see "Paths and environment variables"). The proposal was: → on a folder result opens the folder inside the launcher (Ctrl+K
  still opens its actions): a path chip, the folder's items with size, file count and date. Typing filters the direct
  items first, then matches anywhere below it (the service's `in:` search) with their relative path. Sort by name, size or
  modified (Ctrl+S cycles; the header shows the order). → on a subfolder goes in; ← or Backspace with an empty filter goes up,
  also above the starting folder; Esc returns to the results. The backend is ready: `children` sorts by size, name or
  modified; `search` takes `in:`. Use case: you remember the parent folder's name, not the file's.
- **One "Open shell ›" row** · `done` 2026-11-28, confirmed by the user (user request). Folders: "Open shell
  here ›", files: "Open shell in its folder ›", with Terminal, PowerShell 7 and Command Prompt, each also as administrator.
  Ctrl+Enter and Ctrl+Shift+Enter still work on folders. The Ctrl+K filter searches submenu rows, so `admin` finds them.
- **Numbered rows in the action list** · `done` 2026-11-28, confirmed by the user (user request). Ctrl+1…9 and
  Ctrl+0 run the first ten rows as shown, numbered on the left. On the result list Ctrl+1…9 still sends to a workspace.
- **Bold matched letters** · `done` 2026-11-28 (user request). Bold instead of SemiBold (`HighlightedTextBlock.cs`).
- **Launcher settings window** · `doing` (user request). Built 2026-11-28 with the pages whose settings already
  existed: Open with, Aliases, File index (see `launcher.md`, Settings window); `verify` with the real keyboard and mouse.
  The rest, agreed with the user on 2026-11-28 for a later session (each needs launcher wiring first):
  - **General page** · `done` 2026-11-30, `verify` live. The hotkey is applied (re-registered, with a "press the new
    keys" field, and a status line when another program holds it), window width, home-screen sizes, and "Open windows
    first" as a switch (the user's choices).
  - **Search page** · `done` 2026-11-30, `verify` live. Providers on/off (a scope with none left loses its chip and
    prefix) and section sizes (0 = keyword-only: only through the prefix or chip). Left as `idea`: provider order and
    editable scope prefixes.
  - **Workspaces page** · `idea` · S. A read-only overview (the user's choice): each monitor with its group and
    workspaces, a Sync now button, and the settle watch on/off (needs a setting in `WorkspaceManager`).
  The proposal was: A normal window (the popup closes on blur), same theme, opened
  from a "Launcher settings" command and Ctrl+, in the launcher. Pages: General (hotkey), Search (providers on/off and
  order, section sizes, prefixes), Aliases (list, edit, remove), Open with (rules below), File index (GlazeIndex drives,
  excluded folders, demoted names through its pipe; replaces "Index settings UI"), Workspaces. It writes `settings.json`,
  which the launcher already watches.
- **Open with, including custom apps** · `done` 2026-11-28, `verify` with the real keyboard and real apps (user
  request; flow agreed with the user as proposed; files only, folders weren't wanted). See `launcher.md`, Result actions.
  Follow-ups: **Choose an app ranking** · `idea` · S: indexed copies of the same exe crowd the list (`notepad` → eight
  Wine copies); prefer Program Files and the user's apps, or group copies by name. **Folder rules** · `idea` · S: Open with
  › on folders (VS Code on a folder) if wanted later. The proposal was: Ctrl+K ›
  Open with ›: the user's rules for this extension first, then the apps Windows registers for it (`SHAssocEnumHandlers`, the
  list Windows' own Open with shows), then "Choose an app…", which searches apps and indexed `.exe` files and then offers
  "Always offer for .txt". A rule: name, exe, arguments with `{path}` `{folder}` `{name}` (default `"{path}"`), extensions
  (or folders), and optionally make it the Enter action for those extensions. Example: `.txt`, `.md` → VS Code.

### Actions on results

- **App → Open file location** · `done` 2026-11-27. Selects the app's target exe in Explorer; windows have it too. Not
  offered for packaged apps, whose files sit in `WindowsApps`, which Explorer can't open.
- **Window → Close / End task** · `done` 2026-11-27. Close (Ctrl+W) sends a normal close through GlazeWM; End task kills
  the process after a second Enter in the action list and has no shortcut.
- **Window → Move to workspace** · `done` 2026-11-27. A submenu with slots 1–9 of the monitor you're on (what's on each,
  Ctrl+N, Shift+Enter to stay); apps have the same as "Open on workspace".
- **App → Run as administrator** · `done` 2026-11-28. Ctrl+Shift+Enter or Ctrl+K; offered where the Start menu offers it
  (programs and desktop-bridge Store apps), a muted row for UWP apps. Confirmed by the user with real UAC prompts (approve
  and cancel, Win32 and packaged). See `docs/launcher.md` (Result actions).
- **Window → Run as administrator / restart elevated** · `idea` · S. Same helper on a window result: start the window's
  exe elevated (optionally after closing it). Needs the exe path, which window results already have.
- **Action list: closer filter matching** · `idea` · S. The action filter uses the result matcher, so loose subsequence
  matches show too (`end` also lists "Close window"). Consider prefix and word-start matches only for the short action list.
- **Folder → Open terminal here** · `done` 2026-11-28, `verify` with the real keyboard. Indexed folders: Terminal here
  (Ctrl+Enter), as administrator (Ctrl+Shift+Enter), PowerShell and Command Prompt here, each with its own "as
  administrator" row; since grouped under "Open shell here ›" (see Navigation, scopes and settings).
- **File → Terminal / PowerShell / cmd in its folder, also as administrator** · `done` 2026-11-28, `verify` with the real
  keyboard (user request). Same rows as folders, opened in the file's own folder. Checked through the pipe only.
- **Aliases for files and folders** · `idea` · S. Index results use `path:` usage keys, which `AliasBook` and its
  "Add alias…" rows don't know yet.
- **Open with… for files** · `idea` · S. The Windows "Open with" dialog, and the app list for the file's extension.
  Superseded by "Open with, including custom apps" above.
- **`.sln` / `.slnx` → Open with Rider, Visual Studio or VS Code** · `idea` · S–M. Detect which IDEs are installed. Depends on file results (recent files below).
- **Aliases** · `done` 2026-11-27. Extra names for apps, folders and commands, so `codex` finds ChatGPT. Ctrl+K › Add alias…
  (text entry, can move an alias from another result), Aliases › to remove; exact and prefix matching only; a tag shows
  when the alias matched. See `docs/launcher.md` (Using it, Result actions). Checked through the pipe only.
- **Aliases: a list of all aliases** · `idea` · S. Today the full list is `settings.json`; a command or prefix that lists
  every alias with its target (and remove) would help once there are many.
- **Text entry for other actions** · `idea`. The text-entry action level built for aliases (`ResultAction.Input`) could
  serve web search, a calculator, or "Rename" style actions.

### Context: the window that was active when the launcher opened

- **Explorer in front** · `idea` · M. When the launcher opens over an Explorer window, offer "Terminal here" and
  "Duplicate this folder" (a second Explorer window on the same path, tiled next to it on the same workspace),
  showing the folder name and path. Reading the current path uses the Shell windows collection; `ExplorerTabs.cs`
  (2026-11-30) already reads every tab's folder and which one is active, so this can build on it.

### New result sources (providers)

- **Go to workspace** · `done` 2026-11-27. A query that is only `@19` (or `@3`, using the usual one-digit rule) shows "Go to workspace N" on top; Enter switches.
- **GlazeWM cheat sheet** · `done` 2026-11-30, `verify` live (moved from the older launcher; user decisions: prefix `!`,
  chip "Keys", keyword-only by default, Enter runs a GlazeWM binding, `cheatSheetHotkey` empty by default, `--keys`,
  YamlDotNet). The Keys scope lists GlazeWM's keybindings and binding modes from the live `config.yaml` (read only,
  re-parsed when it changes) and the launcher's own keys from its settings, searchable by title, keys, command and
  group, with keycaps. See `docs/launcher.md` (Using it, Known issues). Follow-ups:
  - **`InLauncher` from the key handling itself** · `idea` · S. The in-launcher key list is written next to
    `MainWindow.HandleKey` and kept in step by hand; a table both read would keep them from drifting.
  - **WorkspaceManager and `GLAZEWM_CONFIG_PATH`** · `idea` · S. The cheat sheet honours GlazeWM's config-path override;
    the workspace sync still writes `%USERPROFILE%\.glzr\glazewm\config.yaml` only.
  - **GlazeWM's `general` commands** · `idea` · S. `startup_commands` and the window rules aren't keys, but a "what runs
    at start" view could reuse the parser.
- **Shortcut folder** · `done` 2026-11-30, `verify` live (moved from the older launcher). `indexedFolders` (Settings ›
  Search › Shortcut folders; default none): `.lnk` shortcuts to folders, shares, files and apps, `.url` links and plain
  files become results with the folder's badge, in their own "Shortcuts" section after Apps (4 rows) and in `?`;
  watched, not polled; network targets never contacted. See `docs/launcher.md` (Using it, Known issues). Follow-ups:
  - **"Open shortcut folder" command / "Add to shortcut folder" action** · `idea` · S. The older launcher had a command to
    open the folder and a way to make a new shortcut (its `CreateShortcut`); here you add shortcuts in Explorer.
  - **Run as administrator keeps the shortcut's arguments** · `idea` · S. Today it runs the target exe; `runas` on the
    `.lnk` itself would keep its arguments and working folder.
  - **`@N` for app shortcuts** · `idea` · S. Open an app shortcut on workspace N like an app (needs the launch-then-move
    path apps use).
- **Recent files** · `done` 2026-11-28 as "Recently opened" on the home screen and in the Files scope. Start from Windows' own recent items (`%APPDATA%\Microsoft\Windows\Recent`), which needs
  no indexing service. Later perhaps per-app jump lists.
- **File and folder index, Everything-style (shared helper)** · `done` 2026-11-28. GlazeIndex
  ([`indexer.md`](indexer.md)) walks the drives, follows the USN journal and serves searches over a pipe; the launcher
  shows its files and folders. Since 2026-12-02 it runs only as the user (the Windows service mode that read the MFT was
  removed, the user's decision). Follow-ups:
  - **Review fixes (2026-12-02)** · `done`. Per-user only; one owner for the pipe; snapshots at stop and log-off instead
    of every 10 minutes; settings changes in order, durable, repaired field by field; 32 unit tests. See indexer.md.
  - **Move the home PC off the service** · `ready` · S, needs admin once. Steps in indexer.md, "Moving from the service";
    then check the imported drives and the first walk times of C, D and E.
  - **Two users on one PC** · `idea` · S. The pipe name is machine-wide, so only one user's GlazeIndex runs; a name per
    session (and the launcher asking for it) would fix it.
  - **Path lookups without a full scan** · `idea` · M. `Index::resolve` and `children` scan every entry (a few ms on C);
    a child index would help the space map.
  - **Snapshot checksum** · `idea` · S. Structural checks catch truncation, not bit flips; a checksum changes the format
    (one walk after the upgrade).
  - **Verify the pipe's server** · `idea` · S. The launcher trusts whoever serves the pipe; checking the server process's
    path (`GetNamedPipeServerProcessId`) would close squatting while GlazeIndex isn't running.
  - **exFAT and ReFS drives** · `idea` · M. Today only NTFS; the folder walk already works there, changes would need
    `ReadDirectoryChangesW`.
  - **Drives added while running** · `idea` · S. Watch for new volumes (`WM_DEVICECHANGE` / volume notifications).
  - **Ranking from use** · `idea` · S. Frecency already lifts opened results in the launcher; GlazeIndex could also learn
    which folders are opened and boost their contents.
  - **Search syntax** · `done` 2026-11-28. `*.zip` / `ext:`, `file:` / `folder:`, `in:D:\Mods`, `sort:size`, typed into the
    query (the launcher gets them as is) or as request fields.
  - **Index settings UI** · `done` 2026-11-28 as the launcher settings window's File index page (drives, excluded
    folders, demoted names, hidden files; `create_journals` isn't shown). The service's settings (drives on/off, excluded folders, demoted names,
    `search_hidden`, `create_journals`) are only reachable through the pipe and the CLI (`--enable D:`, `--exclude …`).
    A page in the Zebar settings popup or a launcher command; `status` already lists every drive with what a UI needs.
  - **Launcher: exclude from a result** · `done` 2026-11-28; browse rows of excluded folders offer Include again. Ctrl+K on a folder result › "Exclude from the index" (`exclude` request).
  - **Recent files in the launcher** · dropped 2026-11-28. The service's `recent` request lists mostly app data (Steam
    manifests, torrent state, saves, build output) even with noisy places skipped; Windows' Recent items are used instead.
- **Paths and environment variables** · `idea` · M. Typing `%appdata%`, `C:\…` or `~` behaves like Win+R: expands the
  path, suggests child folders as you type, and opens the folder or file.
- **Explorer windows and tabs** · tabs `done` 2026-11-30, `verify` live (moved from the older launcher). Every tab of
  every GlazeWM-managed Explorer window is a result (`search.providers.explorerTabs`, on; own "Explorer tabs" section,
  `search.sectionSizes.explorerTabs`); Enter switches workspace, selects the tab and focuses the window. Shell windows
  collection plus `ShellTabWindowClass`/`IShellBrowser` and UI Automation (`ExplorerTabs.cs`).
  - **Folders open in an Explorer tab** · `done` 2026-11-30, `verify` live (moved from the older launcher; user decision:
    default `window`, today's behaviour). `folders.openIn = tab` (Settings › General › Folders): Enter on any folder
    result switches to a tab already showing it or opens a new tab in an Explorer window (this workspace first);
    Shift+Enter a new window.
  - **Explorer windows GlazeWM doesn't manage** · `idea` · S. Only managed windows are listed (as for browsers), so a
    floating-ignored Explorer window or one with GlazeWM down is missing.
- **IDE tabs (VS Code, Rider, Visual Studio)** · plugin protocol and launcher host `done` 2026-12-04 (user request; design
  agreed with the user: live plugins announce themselves on a pipe, scripts through a manifest folder, push and query
  searches, types extending `path` / `url` / `window` / `text` for the launcher's own actions). Spec:
  [`plugins.md`](plugins.md); host: `launcher/Plugin*.cs` (see `launcher.md`). Next, in a **separate public repository of
  plugins** (a folder per plugin): the **VS Code extension** · `ready` · M: open tabs (push, `{`) and recent folders
  (push, shared), Focus tab plus the `path` built-ins. Then Rider and Visual Studio the same way.
- **Plugin protocol, later versions** · `idea`. From the spec's "Reserved for later": text-entry actions (a text field like
  Add alias…), submenus and drill-down results, more base types (`command` for a GlazeWM command, `app`), icons as data, a
  plugin's own home-screen section, a plugin describing its own settings. Also: a Settings button to open the plugins folder.
- **Browser tabs, version 2** · without an extension `done` 2026-11-30, `verify` live (moved from the older launcher).
  A browser table (`BrowserProfile.cs`, Edge and Chrome; Brave or Vivaldi is one entry), titles without Chromium's status
  suffixes, and the active tab's URL from each window's address bar, matched scheme-insensitively and shown in its
  subtitle (`browserTabs.matchUrls`, on; Settings › Search › Browser tabs). Still open:
  - **Site icons (favicons) for tab rows** · `done` 2026-11-30, `verify` live (moved from the older launcher).
    `browserTabs.siteIcons` (on): the page's icon from the browser's own `Favicons` database (by the active tab's URL, or
    the title through `History`), the browser on the corner chip. Private copies in the launcher's `cache\`, deleted on
    exit. Favicons for other results (favorites use them) go through `ResultItem.PreferredIcon` and `SiteIcons`.
  - **Browser favorites (bookmarks)** · `done` 2026-11-30, `verify` live (moved from the older launcher; user decisions:
    own "Favorites" section after Browser tabs, 3 rows; site icons follow `browserTabs.siteIcons`; a `detectOpen`
    switch; Ctrl+↵ new tab and aliases; the folder list on Settings › Search). Bookmarks in folders named in
    `favorites.folders` (default `Launcher favorites`), every Edge and Chrome profile; in All and `^`; badges
    `★ open · ws 11` / `★ open?` / `★ favorite` from active tabs' URLs and History titles; Enter goes to the open tab
    (live check) or opens a new tab with `--profile-directory`, Shift+Enter a new window.
    - **A window of the favorite's own profile** · `idea` · S. A new tab goes to a window of the right browser on the
      nearest workspace, but the browser then opens it in that profile's last window, which may be elsewhere. Telling a
      window's profile apart (its title or the profile button's accessible name) would let the launcher focus the right one.
    - **Favorites in Recent** · `idea` · S. Favorites record frecency but, like tabs, never show on the home screen.
      Showing recently used ones under "Recent" is a small change if wanted.
    - **Firefox bookmarks** · `idea` · M. `places.sqlite` (copied like History) holds bookmarks and titles; it needs its own
      reader and opening rules (`-P <profile>`), and Firefox tabs aren't readable yet (see below).
  - **URLs of background tabs, Firefox** · `idea` · L. UI Automation only gives the active tab's URL and only Chromium
    browsers. A browser extension plus a native messaging host would add every tab's URL, Firefox, and possibly history,
    at the cost of installing something in each browser. Decide whether that trade is worth it before building.
  - Only windows GlazeWM manages; fullscreen and collapsed tab groups are unchecked.
- **Clipboard history** · `done` 2026-12-02, `verify` by hand (user request; feature 2 of the series below). The launcher's
  own listener (`AddClipboardFormatListener`; not Win+V's history), the Clipboard scope `"` (not in All unless
  `search.sectionSizes.clipboard` > 0), its switch `search.providers.clipboard` (on by default), 100 entries for 7 days,
  memory only unless `clipboard.persist` (DPAPI-encrypted `clipboard.dat`), private entries skipped. Enter pastes into
  the previous window, Shift+Enter copies, Ctrl+Delete forgets, "Clear clipboard history" (↵ twice). See
  `docs/launcher.md` (Using it, Known issues). Follow-ups:
  - **Images in the history** · `idea` · M. `CF_DIB` / PNG entries with a thumbnail as the row's icon; they need a size
    cap of their own and, with `persist`, a larger file (or images kept in memory only).
  - **Pin entries** · `idea` · S. Pinned entries never age out or count against the limit (Ditto and Win+V have this).
  - **Paste as plain text / with another key** · `idea` · S. Some terminals paste with Ctrl+Shift+V; a per-app paste key
    (by process name) or a "Type it" action (`SendInput` with Unicode characters) would cover them. An elevated window
    can't be typed into by a normal program at all; the text stays on the clipboard for a manual paste there.
  - **Skip copies from chosen apps** · `idea` · S. A list of programs (by exe name) whose copies are never kept, for apps
    that don't mark their private copies.
- **Windows actions** · `done` 2026-12-02, `verify` by hand (user request; feature 1 of the series below). Lock, Sleep,
  Hibernate, Shut down, Restart, Sign out, Turn off screen, Empty Recycle Bin as commands (`>`, subtitle `Windows`), with
  their own switch (`search.providers.windowsActions`, on by default; no per-action hiding) and a second Enter, the row
  red, for shut down, restart, sign out, sleep, hibernate and emptying the bin. See `docs/launcher.md` (Using it, Known
  issues). Follow-ups:
  - **Sleep on Modern Standby** · `verify` · S. There it turns the screen off; check that Windows enters standby as
    after the power button, otherwise look for another way (`SetSuspendState` fails without S3).
  - **Open Recycle Bin, UEFI firmware settings, Lock and turn off screen together** · `idea` · S. PowerToys has the first
    two; the third is one row more.
- **Launcher features, one session each** (user request 2026-12-02, after Windows actions; each its own toggleable
  provider: a `ProviderSwitches` property + key + `ByKey` row and a Settings › Search row):
  - **Windows Settings pages** · `idea` · M. `ms-settings:` pages (Display, Bluetooth, Sound…), PowerToys' `$`.
  - **Calculator** · `idea` · M. PowerToys' `=`; also as a top hit for a typed expression.
  - **Web search** · `idea` · S–M. PowerToys' `??`, in the default browser.
  - **Clipboard history** · `done` 2026-12-02, see above.
- **Older ideas:** user-defined script commands (JSON), per-workspace "default apps", a setting for the hotkey. All `idea`.

### Launcher bugs

- **Enter ran a different row than the one shown first** · `done` 2026-12-04. Equally good matches ranked by "open windows
  first", so `{app-notes` could put `my-app-notes.txt` first depending on the current workspace; and a late provider answer
  could move the selection just before Enter. Fixed: a title starting with the query wins a tie; the selection is held for
  300 ms after a new query. See `launcher.md`.
- **The launcher closes right after opening over some windows** · `done` 2026-12-04 (mitigated, `verify` with real apps).
  A spurious deactivation while the launcher is still in front is now ignored and logged; every hide is logged with its
  reason. Seen live once on 2026-12-04 over a WinForms dialog window (the launcher stayed open). The cause of the spurious
  deactivation is unknown. Original report, found 2026-12-02: with a small WinForms
  test window (started from PowerShell 7) in front, Alt+Space (the real GlazeWM path) or the pipe's `show` opened the
  launcher (`shown …, foreground=True`) and it was hidden again within 100 ms, while still the foreground window. The
  build before clipboard history does the same, so it's older. Over the GitHub Copilot app it stays open. Unknown
  whether real apps are affected; first check `Deactivated` and `KeyboardLayoutSwitcher.Apply` (per-thread input language)
  with such a window in front.
- **Minimized window isn't restored** · `done` 2026-11-27. The focus path now restores it after switching workspace and waits for
  GlazeWM to see the restore. Not yet checked with a minimized floating window.
- **Minimized apps sometimes missing from results** · `bug` · S–M, needs a repro. First check which apps: apps that "minimize"
  to the tray (Signal, Discord and others can) hide their window instead, and GlazeWM drops hidden windows from its tree, so the
  launcher never sees them. If that's the cause, the fix is in the app result (Enter on the app usually brings its window back) rather than the window list.
  A second cause was found on 2026-11-28 (next item); check whether the earlier reports followed a GlazeWM restart.
- **Open app missing from results after GlazeWM died** · `done` 2026-11-28. ChatGPT was on the
  taskbar but invisible and missing from the launcher: GlazeWM had died with it on a hidden workspace and left it cloaked.
  The launcher now uncloaks such windows (`WindowRescue.cs`), tested by killing GlazeWM. The quick-restart path is untested.
- **Show hidden windows (manual)** · `idea` · S. A command that finds shell-cloaked, unmanaged windows on the current
  desktop without the remembered handles (for when the launcher wasn't running when GlazeWM died). Needs a filter for
  windows Windows cloaks on purpose (suspended UWP frames, input panels).
- **Code review fixes (2026-12-02)** · `done`, `verify` by hand (see `docs/launcher.md`, Known issues). From a review
  of all launcher code: home-screen freeze on an offline network path, one provider holding back the redraw, GlazeIndex
  and pipe requests without timeouts, a failed settings save reported as saved, the workspace sync reverting
  `config.yaml` when GlazeWM is slow, strict GlazeWM tree parsing, unbounded icon cache / frecency / log, History
  re-queried on every open; the two large windows split into files. Left for later (each `idea`):
  - **`--ensure` fast path** · M. The GlazeWM keybinding starts a full WPF process on every Alt+Space just to see that
    the launcher runs; a custom `Main` that forwards before WPF loads (or the supervisor owning it) would avoid that.
  - **Pipe debug commands only on request** · S. `debug:crash`, `debug:hang`, `debug:throw`, `debug:rescue:` work in
    every build; gate them behind an environment variable or a setting (the agents' tests would set it).
  - **Per-session pipe name** · S. `GlazeLauncher` is machine-wide; a second signed-in user's launcher can't serve it
    (now logged once and retried with back-off). Needs the supervisor's client changed too.
  - **One shared History copy** · M. Site icons and favorites each copy a profile's `History`; copies are also taken
    file by file while the browser writes (an unreadable copy is caught; a consistent-but-stale one isn't).
  - **No static `Shared` instances** · M. `OpenWith.Shared`, `ExplorerFolders.Shared`, `WorkspaceGroups.LeftToRight`,
    `IndexStarter` as instances passed in, so tests could run in parallel.
  - **One key table for `HandleKey` and the cheat sheet's `InLauncher`** · M (also under the cheat sheet item).
  - **Lower-cased search keys** · S. `Fuzzy.Match` lower-cases every candidate on every keystroke.
- **Supervisor: launcher started by `--ensure` during a restart wait** · `done` 2026-12-02, `verify` (no supervisor runs on
  the work PC). The supervised start exits with 3 instead of toggling it and ending the supervisor; the supervisor
  replaces it. Follow-ups (each `idea` · S): match launchers by full path instead of by name when replacing them (a dev
  build elsewhere is ended too), and stop with one notice after many quick crashes instead of retrying every 60 s.

## GlazeWM

- **Mass Effect 2 window missing after launch** · `done` 2026-11-28. The live config ignores `MassEffect2`; the user
  confirmed a fresh launch through Legendary Edition shows the game.
- **Alt+N uses the wrong monitor after clicking an empty one** · `done` 2026-11-27. GlazeWM's focus follows windows, so
  clicking an empty desktop didn't change its focused monitor. The launcher now picks the monitor from the foreground window,
  or the cursor when the desktop is in front; the launcher's `@N` uses the same rule. Checked by the user with the real keys.
- **Speed of Alt+N** · `done` 2026-11-27. The launcher handles the keys itself; no PowerShell start per key press.

## Portability: other screens and a new PC

The setup should work on other screen sizes, resolutions and scaling, and be installable on a new PC without hand edits.

What already adapts (checked in the code, 2026-11-27):
- Zebar sizes are logical pixels, so they scale with Windows' display scaling. The default 38px
  bar is 38 physical pixels tall at 100% and 57 at 150%.
- Popups are clamped to the monitor they open on (`openActivityPanel` in `src/activity-panel.ts` divides by the scale factor).
- GlazeWM gaps scale with DPI (`scale_with_dpi: true`). The 54px top gap gives the default 38px bar a 16px margin.
- The launcher's workspace manager finds the monitors at runtime and rewrites the monitor anchors itself.
- The launcher fits the monitor it opens on (`LauncherFit.cs`): smaller on a small or high-scale screen, the width setting
  as its maximum, inside the work area, and again when the monitors change while it's open.

Items:
- **Launcher fits the screen after a monitor change** · `done` 2026-12-02. Going from three screens to one laptop screen
  at 150 % left the launcher at its fixed 720 DIP size (56 % × 76 % of the screen). It now fits each monitor's work area;
  see `docs/launcher.md`. Still to check by hand: a monitor change while it's open, mixed scaling, a visible taskbar.
- **Install script for a new PC** · `idea` · M. One script that builds and installs the widget pack, collector and launcher,
  points Zebar's `settings.json` at the pack, and adds the required pieces to the GlazeWM config (keybindings, startup commands,
  the launcher ignore rule) or offers a full config to start from. Today every step is manual, and the live config isn't in Git
  at all. Probably keep a template of the GlazeWM config in the repository.
  - **Collector path (the only hard-coded path that matters).** The source `zpack.json` keeps a placeholder for the collector
    privilege, and the install script writes the real pack path into the installed copy. Nothing changes at runtime.
    Why: the bar already builds the collector path at runtime from the pack folder (`metrics-feed.ts`), but Zebar 3.3.1
    compares the requested program with the zpack `program` as an **exact string** (`check_shell_privilege` in Zebar's
    `shell_state.rs`): no path resolution and no `%VAR%` expansion. A zpack can't express "this pack's folder".
  - The storage popup's `C:\Windows\explorer.exe` could become a bare `explorer.exe` if Zebar's spawn searches the Windows
    folder (test first).
  - Already portable: the GlazeWM config uses `%USERPROFILE%`, and the launcher has no hard-coded paths.
- **Small and narrow screens** · `verify` · M. 2026-12-02: on a 1920 × 1200 laptop screen at 150 % the graph cards
  left room for only two workspaces; the new Compact mode per card (Zebar: theme and layout) fixes that. Still unchecked:
  what should drop out first on an even narrower screen; whether popup content scrolls or
  gets cut off when a popup is clamped shorter than its design height (the CPU popup wants 780px); whether the CPU heatmap stays
  readable with many more logical CPUs (it draws one row per CPU in a short card).
- **Any number of monitors, adjusted automatically** · `done` 2026-11-27 for one and two monitors. The launcher's workspace
  manager (described in `docs/launcher.md`) handles up to six monitors and syncs on its own, with the merge and restore rules
  below, plus re-tiling self-maximized windows and a 30 s settle watch for windows Windows moves late. Checked by the user with
  "PC screen only", "Second screen only" and Extend. Three or more monitors are untested. The notes below are the design history.
  Before: the workspace groups (`11`–`19`, `21`–`29`) and `workspace.ps1` supported one or two monitors, threw with three,
  and only re-synced when you pressed Ctrl+Alt+R.
  Findings (2026-11-27):
  - **Zebar already adapts.** It checks the monitor list every 4 s (name, position, size, scale) and reopens every open widget
    across the current monitors (`listen_changes` in `monitor_state.rs`, `relaunch_all` in `widget_factory.rs`). The bar uses
    "all monitors", so a new monitor gets a bar within about 4 s. Not yet tested here.
  - **GlazeWM sends `monitor_added`, `monitor_updated` and `monitor_removed` events**, and each monitor has a `hardwareId` and
    `deviceName`. So a resident listener can re-sync on its own instead of waiting for Ctrl+Alt+R.
  Proposal: group *k* is `k1`–`k9`. Group 1 is the Windows primary monitor; the others follow left to right. A resident
  "workspace manager" subscribes to the monitor events and, on a change, does what Sync does now for N monitors: write the
  monitor indexes into the config, reload it, and move workspaces that are on the wrong monitor. Alt+N uses the target
  monitor's group, and picks the monitor under the cursor when the desktop is in front (this fixes the Alt+N bug above).
  **Decided (2026-11-27): the manager runs inside the launcher**, as its own module with no dependency on the launcher UI, so
  it could be split out later. The launcher already holds the GlazeWM connection and can take Alt+1…9 itself, which ends the
  PowerShell start on every key press. Because the workspace keys then depend on the launcher staying up, this goes together
  with the launcher supervisor (Launcher → Foundations).
  **Decided (2026-11-27): workspaces of a monitor that goes away merge into the same slot on the primary monitor.**
  Seen with "PC screen only": GlazeWM moved 21 and 22 onto the remaining monitor with their names, where Alt+N can't reach
  them (only `Ctrl+Alt+N`, the launcher's `@2N`, or the mouse). Rule for the manager, for any number of monitors:
  - After a monitor change, every workspace whose group has no monitor gets its windows moved to slot N of group 1
    (`22` → `12`, `35` → `15`). Group 1 is always the Windows primary, so this also covers the primary itself going away:
    the new primary becomes group 1, and its old group merges.
  - The manager remembers where each merged window came from. When that monitor comes back, windows that are still on the
    workspace they were merged into go back to their original workspace; windows the user has moved since are left alone.
  - Moving windows one by one loses the tiling layout of the merged workspace; that's accepted. Better where possible: if
    the target slot doesn't exist yet, rename the workspace instead, which keeps its layout. GlazeWM can rename with
    `update-workspace-config --workspace 22 --name 12` (already used by `workspace.ps1` Initialize).
  - Seen 2026-11-27: before the screen was turned off, the left (non-primary) screen had 11–19 and the right (primary) had
    21–29, the wrong way round. Nothing re-synced after an earlier display change. After reconnecting, the primary had 1x
    again. The manager must enforce "primary = group 1" on every monitor change, not only when Ctrl+Alt+R is pressed.
  - Still to check: how GlazeWM itself places existing workspaces on `monitor_added`, before the manager relies on it.
  Open questions: whether the config must declare every group's workspaces up front (test what GlazeWM does with workspaces
  bound to a monitor that isn't there), and whether a monitor should keep its group by `hardwareId` across docking.

## Zebar: theme and layout

- **Graph or Compact per metric card** · `done` 2026-12-02 (user request after moving to a laptop screen). Storage, RAM,
  CPU, GPU and Network each have a Graph / Compact choice in Settings → Bar layout; compact shows the icon and value only.
  See `docs/zebar.md`. Still to check by hand: the Settings selects in the live popup, mixed modes, a second monitor.
- **Screen profiles for the bar** · `done` 2026-12-02, `verify` docking (user request). Per screen setup (monitor count,
  resolution and scaling), the bar layout (shown widgets, order, Graph / Compact, battery and language display) and the
  bar height are remembered and saved automatically; other settings are shared. This replaces "inactive" widgets per
  setup (no battery when docked is the docked profile's choice). Settings shows the active setup and can delete others.
  See `docs/zebar.md` (Settings). Still to check by hand: docking to three screens and back, Delete in the live popup.
  - **Rename a screen profile** · `idea` · S. Profiles are named from their screens ("3 screens: 1920×1080 ×3"); a
    custom name such as "Office dock" was left out to keep it minimal.
  - **Tell docks with identical monitors apart** · `idea` · S. The key ignores monitor hardware, so two docks with the
    same resolutions share a profile. Adding the monitors' hardware IDs to the key would separate them.

- **Refined Steel style everywhere** · `done` 2026-11-29 (user's choice of three mocked-up directions). One steel palette
  and one heat ramp (`src/heat.ts`) for the bar and every popup; mirrored two-tone throughput graphs; storage and network
  popups as per-drive / per-adapter tiles with busy % and link use (new collector fields); mini graphs on the bar's storage
  and network cards. The launcher follows the same tokens (see Launcher). `verify` on the live bar with more drives.

- **Configurable bar order and visibility** · `done` 2026-11-28. Settings adds arrows for the
  middle cards and indicators, plus visibility toggles for weather and input language. Hidden
  items keep their positions. Network can move among the other cards, with the clock at the far right.
- **Weather and Input language styling** · `done` 2026-11-28. Use the shared bar frame with a
  thermometer beside the temperature and a small keyboard region flag under the language code.
- **Missing keyboard flag on Windows** · `done` 2026-11-28. Strip Zebar's trailing null from
  the keyboard locale and infer a default region for bare language codes. Verified on the live bar.
- **Input language display choices** · `done` 2026-11-28. Bar layout offers Code only,
  Code and flag, and Flag only. The selected mode is shared by all bars.
- **Bar theme and adjustable height** · `done` 2026-11-28. Chamfered frames, subtle widget tints,
  shared icon geometry, circular drive meters, grouped thermal cells, height-aware controls,
  and the time centered below its date.
- **CPU popup theme and history grid** · `done` 2026-11-28. Chamfered frames, a slimmer overall
  graph, one graph per logical processor on a shared scale, and blue-to-red traces based on usage.
- **Full CPU heatmap and collapsible cards** · `done` 2026-11-28. One heatmap row per logical
  processor, independent remembered collapse states, shared Overview framing, and a stepped title.
- **RAM Activity theme** · `done` 2026-11-28. Teal stepped header, grouped capacity and history
  with a peak readout, and remembered collapse states for Memory Usage and Top 10 Processes.
- **GPU Activity theme and engine history** · `done` 2026-11-28. Green stepped header,
  three collapsible cards, and one mini-graph per engine with a selectable larger view.
- **Network Activity theme** · `done` 2026-11-28. Violet stepped header, remembered Total
  Traffic and Adapters sections, and full-width adapter histories with rates beside the graphs.
- **Network adapter actions** · `done` 2026-11-28. Copy the displayed local IP and open the
  relevant Windows network settings from each adapter card.
- **Theme the bar popups** · `done` 2026-11-28. CPU, RAM, GPU, Storage, Network, and Clock
  share stepped headers and chamfered cards with their own accent palettes. Clock adds
  centered time and date, icon tabs, and matching Calendar and Timer cards.

## Zebar: storage

- **Storage Activity theme** · `done` 2026-11-28. Added the stepped ice-blue header and two
  collapsible cards that remember their state. Six drives still fit at the default popup size.
- **Storage bar palette** · `done` 2026-11-28. Added ice-blue capacity arcs, a matching frame and
  icon, a navy gradient, and cyan/pink rate labels at idle. Verified with six Live rates readouts.
- **Circular capacity meters on the bar** · `done` 2026-11-28. Show used capacity as an arc
  around each drive letter. Per-drive rates or activity marks appear beside the ring.
  Verified in the browser at 34, 38, and 50 px.
- **Disk read and write rates per drive** · `done` 2026-11-27. The bar supports per-drive Live rates
  with fixed-width readouts, Activity marks, or None. The Storage popup shows exact speeds for all
  listed drives. See [Zebar storage](zebar.md#storage-card-and-popup-srcdrivestsx-srcstorage-paneltsx).
- **Drive meter track contrast** · `done` 2026-11-27. Brightened the bar's meter tracks so partially filled
  meters show their full height next to a nearly full drive.
- **Disk activity history** · `done` 2026-11-27. Show all visible drives in the Storage popup with a shared
  scale and history window, a full-width tile for one drive, and scrolling when the grid overflows.
- **Space map, TreeSize-style** · `ready` · M. 2026-11-28: the backend is done in GlazeIndex ([`indexer.md`](indexer.md),
  Requests): `children` (a folder's items with size and file count, biggest first), `largest`, `types`, `stat`, all in
  about 15 ms. What's left is the Zebar view: the collector asks the pipe and passes it to the storage popup; no scan, no
  "Analyze" step. Earlier notes: a separate helper program (not the collector: scanning terabytes is heavy and runs on
  demand) that scans a drive, caches the result and shows where the space goes at a glance. Scan options to weigh: reading the NTFS
  master file table directly (very fast, needs admin) or ordinary directory listing (no admin, slower).
  Discussed with Codex (2026-11-27), not yet agreed in full:
  - **Leave external USB drives alone for now** (the user's decision: they're touchy as it is). Only internal drives on an explicit
    allowlist of volume IDs are scanned or watched, even if Windows gives a USB drive a different letter.
  - **The helper runs only on demand.** "Analyze" on an allowed drive in the Storage popup starts the Rust helper in the background
    for that drive only. Opening the popup or starting Windows never launches it.
  - **Results are saved** (SQLite was proposed). Later visits show them at once with a "Last updated" time; Refresh starts a new scan.
  - **While the analyzer is open,** the helper can watch the selected drive and batch changes, then exit once it's closed.
  - **Measure before adding complexity.** Time to the first useful breakdown, cached navigation speed, and disk activity during a
    scan decide whether NTFS journal-based updates are worth it.

## Zebar: network

- **Network widget** · `done` 2026-11-27. Replaced the bar's Wi-Fi text with a link icon and fixed-width total
  upload and download rates. The popup shows per-adapter traffic history, live rates, local IP and the
  available SSID for active physical Wi-Fi and Ethernet. The bar indicator sits immediately left of the clock.
- **Network adapter options and cumulative totals** · `idea`. Consider a separate virtual/VPN
  breakdown and decide whether traffic totals should survive collector restarts.
- **Upload rate on the bar's Network card** · `done` 2026-12-02 (user request). Download above upload (`↓` / `↑`),
  stacked like a drive's Live rates, in both Graph and Compact; about 4 px wider. See `docs/zebar.md` (Network).

## Zebar: settings

- **More settings** · `idea` · S each: temperature unit, CPU card style (heatmap or sparkline), number of process rows.

## Zebar: code review fixes

- **Code review fixes (2026-12-02)** · `done`, `verify` by hand (see `docs/zebar.md` and `docs/zebar-collector.md`,
  Known issues). From a review of all `zebar-cpu/` code: a damaged `settings.json` reset everything and was
  overwritten at start-up, Settings → Drives forgot unplugged drives, GPU and disk samplers never recovered, the
  Network popup's scale was hidden, a crashed popup needed two clicks, the bar flashed the default layout at start, the
  first full fetch could time out, per-second process-name upkeep, colours read on every redraw, drive tiles rebuilt
  every minute. Added tests for the HTTP routing, the timer and the front end, a shared settings schema, `server.rs`
  and `bar-cards.tsx`. Left for later (each `idea`):
  - **Popups size themselves** · M. Storage and Network heights are computed from constants that must match the CSS
    (`TILE_LIST_CHROME` in `activity-panel.ts`); measuring after the first render would remove them.
  - **Lazy process sampling** · S–M. Most of the collector's CPU; sampling only while a process list is open would save
    it, at the cost of Avg and Peak covering only the time since the popup first opened. The user chose to keep it.
  - **Ring buffers for history** · M. The feed copies up to 900 samples per second and memos scan the window; only
    worth it if profiling shows a cost.
  - **Socket write timeouts** · S. tiny_http doesn't expose the socket; a webview that stops reading a large response
    could stall the sampling thread (not seen).
  - **Local trust token** · S. The Origin and Host checks stop browsers, not local programs (security; deferred).
  - **Heat ramp as CSS variables** · S. `bar.css` repeats some heat colours from `heat.ts`.
