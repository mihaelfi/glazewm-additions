# Backlog: ideas, bugs and checks

Feature ideas, bug reports and checks still to do by hand, with their status. Pick work from here; one item (or one
small group) per session. When you finish one, set its status and add the change to the area doc's change log.

**Status:** `idea` (needs a design discussion with the user first) · `ready` (design agreed, can be built) ·
`in progress` · `bug` (confirmed or reported problem) · `verify` (built, not yet checked by hand).
**Size:** S (an hour or two), M (one session), L (several sessions or a new component).

Finished work leaves this file: its record is the area doc's change log. Work that is built but not yet checked by hand
stays in **Check by hand** below until it's checked; follow-up ideas stay under their area.

The [project guide](workstreams.md) maps conversation topics to the relevant code, tests and decisions.
The shared guide and handoff example were completed on 2026-12-19.

## Check by hand

Built and covered by unit tests, the launcher's pipe commands or headless mockups, but not yet checked with the real
keyboard, mouse, apps or screens. Most of it can only be checked on the home PC (several monitors, docking, Chrome,
VS Code, a laptop battery). Each area doc's **Known issues** says exactly what is unchecked. Delete a line once it's
checked; turn a failure into a `bug` in its area.

The 2026-12-24 office release is deployed at home. The launcher build, 2,077 launcher tests, 29 browser extension tests, the
installer test script and the smoke check passed. Chrome's extension 0.3.1 is connected from both profiles. The hands-on
items below remain open.

- **A monitor connecting** (2026-12-24 fix): with only the main monitor on, connect the left one: no GlazeWM error, 11–19
  stay on the main monitor and the left one gets 21. Then disconnect and connect it again.

**Run the smoke check first:** `installer\diagnostics\Smoke-Check.cmd` (from a bundle) or
`powershell -File installer\diagnostics\Smoke-Check.ps1` (from a checkout), about 15 s, read-only for your windows and
data ([installer/README.md](../installer/README.md#smoke-check)). It checks live what a script can see: the launcher's
queries and rows over its pipe and UI Automation (`=`, `??`, `>`, `$`, `%`, typed paths, `!`, `#`, window rows and Ctrl+K,
file results, `snapshot`, the settings pages), the log's start lines (power throttling, hotkeys, workspace keys), the
browser host copy, the workspaces per monitor, GlazeWM's config, the focus border around a new window, GlazeIndex finding
a new file, every collector endpoint and a bar on every monitor. A FAIL there becomes a `bug`; the lines below are what
it can't see (2026-12-08 classification). `Test-Setup.ps1` and `dotnet test` cover the installer's ZIP and unblock steps
and the calculator's pinned row on ordinary names.

### Launcher (`launcher.md`, Known issues)

- **Recent searches `;` (2026-12-23)** · `verify`. Search `np`, open Notepad; search `?report`, open a file. Type `;`: the
  chip "Recent searches" lists `report` (Files · the file's name · just now) above `np`, each with the clock mark. Enter on
  `report` switches to the Files chip with `report` in the box; Esc, `;` again, Ctrl+Enter on `np` opens Notepad again.
  Type `;notepad`: `np` is found by the result it opened. Ctrl+Delete removes a row and the launcher stays open; Ctrl+K ›
  Clear recent searches needs a second Enter. Copy something and search `"` text, open it: nothing new in `;`. Present
  mode with Private launcher view: nothing recorded. Settings › Home screen › Recent searches rows 3: the home screen shows
  a "Recent searches" section with `; for all`; Search & ranking: the Recent searches row (switch, rows in All, `;`), the
  kept count and Clear recent searches…; F1 › "Search again". Narrator reads a row's text and subtitle.

- **Processes `&` (2026-12-23)** · `verify`. Type `&`: your programs, busiest first, `–%` for half a second then CPU and
  memory in the chip, updating every 2 s while shown (Task Manager's figures should be close). `&edge`: one msedge.exe row
  with its count; Ctrl+K › Instances lists each; type a PID from it: that one process first. Start a throwaway notepad,
  `&notepad`, Enter switches to it; Ctrl+Delete turns the row red ("Press ↵ again to end notepad.exe"), Esc cancels, Ctrl+Delete
  then ↵ ends it and the row goes (the launcher stays open). An elevated program (Terminal as administrator): its row says
  `administrator` and End shows "access denied" on the row. `&glazewm` / `&zebar` / `&svchost` (with Show all processes on):
  "Can't end it here". `&explorer` › Restart Windows Explorer: the taskbar comes back. Settings › Windows & preview ›
  Processes: the three settings apply at once; Search & ranking: the Processes switch hides the chip. F1 › "task manager"
  finds it. Narrator reads a row. Launcher CPU stays low with the list open (one call per 2 s).

- **Subtitle highlights for files found through their folders (2026-12-23)** · `verify`. Type `base acti .bat`: a
  `Start-Activator.bat` under a `…\Something.Base\…` folder shows "Acti" and ".bat" marked in the title and "Base"
  marked in the subtitle's path, in the same accent bold; a word that's also in the name isn't marked in the path; a word
  in two folders is marked in both. Type fast and arrow through the list: no row keeps an old mark. Narrator reads the
  subtitle as plain text. A very long path is cut with "…", so a mark at its end may be out of sight.

- **Rank a result lower or higher (2026-12-21)** · `verify`. Checked on the work PC through the pipe (the "outlook"
  case). By hand: type `outlook`, select the Outlook app, Ctrl+K › Ranking › Rank lower (and the same on "Outlook
  (classic)"): the web mail favourite or tab is the top hit and the apps stay listed in Apps. Hover the app: its tooltip
  says "1 level lower (your ranking setting)". Settings › Search & ranking › Ranking adjustments lists both; Rank higher,
  Always first, Remove and Remove all (two clicks) work with the mouse and Narrator reads the rows. Arrow down to a lower
  result in a typed search: the footer hint "Ctrl+K › Ranking ranks a result lower or higher" shows once. F1, type
  "exclude" or "push down": Help offers "Rank a result lower or higher". A tab adjustment applies to all tabs of that site
  in that profile, built-in and extension rows alike.

- **Category marks (2026-12-19)** · `verify`. Deployed at home and passed the live smoke check.
  Previewed all 23 shapes, mixed results, matching Jellyfin titles and Chrome results.
  Check the tooltips and clicks with a live browser profile at 125% and 150% scaling. Hold Ctrl and
  confirm the subtitle marks remain visible alongside numbers.
- **Present mode Ctrl hint (2026-12-19)** · `verify`. Deployed at home. Tested a tap, hold and pause in isolation.
  On the presentation screen, hold Ctrl with results numbered and check for one explanation after
  350 ms. Try a quick Ctrl+K, private view and disabled numbering. None should show the number hint.

- **Result rows reused (2026-12-15)** · `verify`. With the real mouse and Narrator: hover a learned result (picked before
  for what you typed): its tooltip says why ("Picked 3× for 'co' …"), and after typing more the tooltip on the same row
  position follows the new result; a plain row shows none. A tab row in a browser with several profiles shows its profile
  badge (and its tooltip); other rows don't. Type fast through `c`, `co`, `cop`: no row keeps an old highlight, badge or
  icon; arrow down past the visible rows and type again: the list is back at the top with its header. Narrator reads the
  new rows and the count once per new search, as before. Since 2026-12-16 the Ctrl+K list too: with the mouse and
  Narrator, open it on a window, type a filter and clear it, open a submenu and go back: the rows, the first selected and
  the selection motion as before, and Narrator reads the rows.

- **Consistency and discovery (2026-12-12)** · `verify`. With the real keyboard, mouse and apps:
  - Ctrl+C on a file, a folder, a tab and a calculator result copies its path, URL or result (paste it somewhere); with
    text selected in the search box Ctrl+C copies that text instead. Ctrl+Shift+E on a file, app or window opens its
    location; Ctrl+Shift+C on a folder or file opens Terminal there; Ctrl+Shift+V on a rich clipboard entry pastes plain.
  - F1 lists `??`, `@N`, the path starts and the plugins' own keys under "Inside the launcher".
  - Settings › Keys › Consistent shortcuts on: Ctrl+↵ on a folder opens a new Explorer window, on a file opens it, on an
    app a new window, on a window brings it here; Ctrl+Shift+↵ on a rich clipboard entry does nothing (Ctrl+Shift+V
    pastes plain); Ctrl+K on a window, a file and a folder lists rows in the same order. Off: all as before.
  - `downloads` → Ctrl+K: Open shell here ›, Open file location, Copy path; Ctrl+↵ opens Terminal there.
  - A window result's Ctrl+K: Toggle floating, Keep on top and Move to monitor › act on that window without focusing it.
    `%temp%` → Ctrl+K › Add alias works and the alias finds it. `> fullscreen` shows GlazeWM's key in its subtitle.
  - `@3 report.xlsx`, `@3 downloads`, `@3` + a favorite, an app shortcut and a Settings page: Enter opens it on 3 and goes
    there; Shift+Enter opens it on 3 and stays here (watch that the right window moves, also with the program already
    open). A tab: `@3 inbox` moves its browser window; Ctrl+3 on a tab does the same, Ctrl+Shift+3 stays.
  - Ctrl+Delete on a Recent row and on a Recently opened row: it goes at once; Settings › Home screen › Show them again
    brings the Recently opened ones back.
  - Ctrl+K › Pin to Home on an app, a file and a favorite (with "Favorites in Recent" off): a Pinned section on top, in
    pin order; Enter on the empty box still runs the first row (now the first pin). Delete a pinned file: "not available
    now" with Unpin. Clipboard Ctrl+K shows Keep / Stop keeping.
  - With the browser extension connected: a tab on another workspace has Bring window to this workspace and Move window
    to workspace › in Ctrl+K, and Ctrl+3 moves its window.
  - Stop GlazeIndex (`GlazeIndex.exe --stop`), type `report` in All: "File search isn't running" under Files; Enter starts
    it and the files come back. `^` with no browser open says why it's empty. A window's footer reads `Ctrl+K +N actions`.
  - The This window # chip, Actions and Help buttons at 560, 640 and 720 px and at 100, 125 and 150 % scaling, with
    several plugin chips: nothing overlaps, the chips still scroll, the footer drops hints before the buttons. Click This
    window on a search, then Esc: the same text, scope and selected row come back. Typing still goes to the search box
    after a click; Narrator reads the buttons' names. Settings › Appearance › the buttons off: as before.
  - F1 over: a typed search, a folder being browsed, Ctrl+K (and a submenu, with a filter), the Keys list: F1 or Esc puts
    each back exactly (text, caret, selected row). In Help type `move current window`, `zip`, `timer`, `launcher width`,
    `nickname`: the right row first; Enter prepares it (nothing runs, nothing moves); `#`, `??`, `@3`, `*` stay literal.
    `help`, `tips` and `shortcuts` in All open it. With Keys off, Help still opens. Narrator reads the rows.
  - Hints: on a fresh settings file a file row ends its footer with "@3 after the text opens it on workspace 3"; after
    `report @3` it's the Ctrl+C one; after Ctrl+C the F1 one. A narrow launcher drops the hint before other parts.
    Settings › Home screen › Show the hints again brings them back; with the first-run tip already dismissed there are none.
  - Settings › General › Workspaces left to right re-syncs the workspaces; Files & folders › Shell listed first: Command
    Prompt makes Ctrl+↵ on a folder open cmd; File search from 2 letters finds files at `ab`.
  - Search & ranking › Open windows first off: the home screen's Open windows go by workspace, this one's first.
  - The chips read Open windows and Windows settings and still fit (scrolling) at 560 px; the home footer with `$ Windows
    settings`.
  - Ctrl+K › Open folder with › on an indexed folder, `downloads`, an Explorer tab and a folder shortcut: the installed
    VS Code / Rider / Visual Studio open that folder; an `openWith` rule with file type `folder` comes first. With none
    installed, one muted row says how to add one.
- **Everyday language, roadmap S1–S4 (2026-12-12)** · `verify`. With the real keyboard, a screen reader and the live launcher:
  - F1, then type `send this program to another desktop`, `move to monitor two`, `bring that window here`, `paste without
    formatting`, `clipbaord history` (a typo): the right feature first, with its example; Enter only prepares it.
    "Keyboard shortcuts" still comes first for `shortcuts`; `#`, `??`, `@3`, `*` stay literal.
  - Settings › Search & ranking › Help in All › Suggest Help for questions on: `send this window to the other screen` in
    All ends with **How to: Move a window to another monitor**; Enter opens Help on it with the text; Esc brings the
    search back with the same text. `co`, `outlook`, `cot`, `open downloads`, `make text bigger`, `move window` and a
    file or app you have: no such row, and Enter runs what it did before. Off again: rows as before ("Try *…" back).
  - With file search on, type a question whose words are also in a file name of yours and wait: the file takes the
    selection (and may remove the row); the row never moves above it.
  - Narrator or NVDA on the "How to…" row and on Help's rows: each read once, the row's matched words included, nothing
    read twice on a refresh. The row and Help's text at 560 px and 150 %: nothing overlaps.
  - The human trial (roadmap D5) with a few people's own questions: how often Help's first three have the feature.
- **Desktop workflows W1–W7 (2026-12-12)** · `verify`. With the real keyboard, Explorer, Edge and VS Code:
  - W1: Explorer on a local folder, Alt+Space, `#` → Search inside this folder: the crumb shows the folder (full path on
    hover), typing finds files in it and below; Esc is back on the `#` row; Ctrl+F and the crumb's ✕ search all files
    with the same text. Not offered on This PC or a share.
  - W2 (Settings › Windows & preview › Recent windows on): editor → browser → a call app, each for a few seconds; in the
    call, Alt+Space `<`: Recent windows lists the browser then the editor; Enter goes to exactly that window; close one
    and Enter on its row says "That window was closed". Lock and unlock the PC: the list is empty. `Return to recent
    windows` in All opens it; with the setting off it isn't there.
  - W3: migrate to the browser extension 0.3.0 and install the VS Code extension 0.2.0; the `plugins` pipe command logs their
    capabilities and growing activation counts as you switch tabs; an InPrivate window's tabs are never counted.
  - W5 (Settings › Search & ranking › Combine duplicates on): a favorite whose page is open in a tab of the same profile
    shows once in All (★ in the chip), Enter switches to the tab, Ctrl+K has Open in new tab · favorite; a file open in
    VS Code and found by file search shows once. Off: both rows as before; `co`, `outlook`, `cot` unchanged either way.
  - W4 (Recent windows and "Also remember which tab or document" on): read tab A, then tab B of one Edge window, then a
    call app; `<` lists B and A of that window; Enter on A switches to tab A and its window. Close tab B and Enter on its
    row: "closed", and the window stays. With VS Code 0.2.0: two editors, then Enter brings back the first.
  - W6 (Settings › Browser & tabs › Review links: `https://github.com/<owner>/<repo>/pull/ => <your checkout>`): `#` over
    a pull request tab has Focus local checkout (with VS Code 0.2.0 on that folder: focuses it; without: Open local
    checkout with ›); `#` over that VS Code window has Back to review, which switches to the pull request tab.
  - W7 (Settings › Windows & preview › Projects on): with folders open in Explorer and pages in Edge, Alt+Space `save project`,
    Enter: the checklist lists them unchecked; Enter checks one (the row stays selected), Ctrl+Enter asks for a name, Enter
    saves and shows `Project: <name>`. Close one folder window and a tab; Enter on the project: they say not open, the rest
    open; Enter twice on Open missing reopens exactly those; again: Nothing missing. Rename keeps its pin and alias; Delete
    project only removes the row. With VS Code 0.2.0: its folders are offered and say open or not open.
- **Roadmap bug fixes R1–R7 (2026-12-12)** · `verify`. With the real keyboard, mouse, apps and GlazeIndex:
  - R7: with Copilot open both as the desktop app and as an Edge tab, type `co` → `cop` → `copilot` in All: the winner
    may change, but the other one stays second (under "Top matches" when it had to be moved); ↓ then Enter runs it.
    Also `coilot` (a letter dropped) and `pilot`. Watch whether tab titles matched letter by letter now add noise to All.
    Also with the browser extension connected, and with the launcher on a narrow screen.
  - R1: in Files, `*.zip sort:modified` on a cold start: no "Try *…" row; with two ordinary words that find little in
    All, the hint row gives way to a late file result (Enter runs the file), and stays when you arrowed onto it.
  - R2: search a file, delete it, close and reopen the launcher, search again: it's gone. Stop GlazeIndex: the Files
    footer says it isn't reachable; start it: results come back within about 15 s without retyping.
  - R3: `*.zip`, `*.zip sort:size`, `*.zip sort:modified` in Files and All: biggest or newest first (the footer names the
    sort, a date sort shows the time); a folder-scoped `%userprofile% *.zip sort:size` too.
  - R4: one app with windows on three workspaces: Enter on the app visits each in turn.
  - R5: a page alias (`url:`) for a tab, with the browser extension connected: the alias finds the tab, and no second
    "Page · not open" row.
  - R6: Run as administrator, answer No: the app doesn't move up for that text (hover shows no new pick).

- **Smarter result order, stage 1 (2026-12-09)** · `verify`. With the real keyboard and mouse:
  - Type a short text (`ch`) and pick the second result three times: it comes first for `ch` (not for `c` or `chr`);
    hovering a row shows why ("Picked 3× for 'ch' …"); Ctrl+K › Ranking › shows the same line, Pin first for 'ch', Forget
    for 'ch' and Forget usage (a second Enter), and each changes the order at once.
  - While typing on, the top result doesn't flicker between near-equal rows; after ↓, a late file or tab result doesn't
    take first place.
  - Settings › Search & ranking: "Learn from what I pick" off gives the older order; Reset learned ordering (two clicks)
    and its count line; the settings search finds both (`learn`, `reset`).
  - After a week or two of use: `debug:ranking-report` over the pipe writes `ranking-report.txt` with sensible numbers;
    decide on Stage 2 from it (Launcher › Result order).
  - Home PC: the first start imports `usage.json` (the log's `usage:` line says how many), the home screen's Recent rows
    are unchanged, and the browser extension's tabs learn per page.

- **Launcher backlog batch (2026-12-08)** · `verify`. With the real keyboard and mouse:
  - The tip on the home screen: Enter on an empty box still runs the first recent item, ↑ then Enter opens Keys, and the
    tip is gone after F1 or Ctrl+K; Settings › General › Accessibility shows it again. No default `cheatSheetHotkey`:
    every candidate clashes (launcher.md, First-run tip).
  - Present mode with Reduce motion on, and with Windows' animations off: lines appear and go without sliding, a
    repeated key doesn't pulse, click rings stay still, and the idle fade still clears the lines.
  - Open Recycle Bin and Lock and turn off screen for real (does the lock screen stay dark?). UEFI firmware settings
    at home with admin rights: the UAC prompt, then the firmware screen; a declined prompt does nothing.
  - Ctrl+K filter: `end`, `win`, `raa`, `admin` on a window and a file; the switch in General › Keyboard.
  - Choose an app… on a `notepad` search with several copies indexed: one row, "N more copies", Another copy ›.
  - Ctrl+K › Open with › on a `.sln` with Visual Studio, Rider or VS Code installed (VS Code opens the folder); the
    Settings › Open with › Solutions switch.
  - `??` then words, Enter: the default browser opens the search; Settings › Search's address field (DuckDuckGo, a
    refused address, Default) and the switch.

- **Accessibility (2026-12-08)** · `verify`. Names and the announcer's text checked over UI Automation. With Narrator
  (Ctrl+Win+Enter) or NVDA: open the launcher, type, ↑ ↓ (hear the count and each row), Ctrl+K, a confirm row; Settings:
  Tab through General (field names, headings with H in scan mode, a refused hotkey read aloud), Tab to "Edit settings.json"
  and Enter. Without a screen reader: F1 and F1 again, General › Reduce motion on and off, nothing else changed on screen.

- **Browser host from its own copy (2026-12-07)** · `verify`. Checked live on the work PC in Edge (the launcher's copy, the
  manifest moved, the extension reconnecting through the new host) and at home in Chrome (the native relay connected and
  published tabs). Still to check: a launcher update while a browser holds the old copy (renamed aside, the next
  connection runs the new one, the old one deleted at a later start); the installer's registration on a clean PC and an
  update over an install whose manifest named `GlazeLauncher.exe`; `Register-Host.ps1 -Unregister` while Edge runs.
- **Apps hidden to the tray (2026-12-07)** · `verify`. Deployed; checked live through the pipe with throwaway windows
  (see launcher.md). With a real tray app (Signal, Discord, Teams, Slack): close its window to the tray, then type its
  name: the app shows `● hidden` and Enter brings the window back on the current workspace, focused. An app hidden
  before the launcher started still shows Open (does relaunching bring it back?).
- **Clipboard rich text (2026-12-07)** · `verify`. Copy formatted text from Word, Outlook, Edge and VS Code (Rich badge),
  paste it from `"` into Word and Outlook (the formatting stays); a large Excel range (the launcher stays responsive while
  Excel renders); copies still recorded after the move to a reader thread; Settings › Clipboard's formatting check box;
  Ctrl+Shift+Enter on a Rich entry pasting plain text, and "Paste plain text by default" swapping it with Enter.
- **Clipboard preview (2026-12-07)** · `verify`. Arrowing through `"`: text, long text with its footer, code in a
  monospace font, an image, copied files, a Word copy as a white page, a browser copy with the HTML note; the shape
  following the content; swapping with a window row; Settings › General's "Also preview the selected clipboard entry".
- **Clipboard preview: select, highlights, wrapping, large image (2026-12-16)** · `verify`. Checked on the work PC with
  real mouse input and the pipe. By hand: drag across lines (and past the bottom edge, which scrolls), double-click a
  word, triple-click a line, Shift+click; Ctrl+C and then paste elsewhere (exactly the selected part, CRLFs and tabs as
  copied); Ctrl+K › Paste selection into Notepad; typing right after selecting goes to the search box, Esc closes; a new
  row clears the selection; the search words highlighted and scrolled to in a long entry; a long code line wrapped, and
  with Settings › "Wrap long lines…" off, one row with Shift+wheel sideways; a Word copy (RTF page) selected and
  highlighted; Space (empty box), Ctrl+Enter and a click on the preview image open the large view; wheel at a corner,
  + / − / 1 / 0, drag and arrows to pan, Esc / Space / a click outside the image close it on the same row; a screenshot
  larger than the screen fits; Narrator reads the preview text (scan mode) and hears the image view open; Reduce motion
  (no fade); a 150 % screen and a second monitor.
- **Paths and environment variables (2026-12-07)** · `verify`. Deployed; checked live through the pipe (see launcher.md). With the real
  keyboard: `%user`, `%appd`, `%temp`, `%prog`, `%appdata%` then Enter (opens) and → (browses), Ctrl+K on a path variable
  (Terminal here), a text variable (Enter copies), a secret (masked; the second Enter; not in the clipboard history nor
  Win+V); a variable set in Windows' dialog showing on the next open; typed paths in All: `C:\Win`, `c:\windows\`,
  `~\AppD`, `.\` over an Explorer window and `..\`, a share (`\\server\share\` → completes, a gone server holding back
  nothing), `%appdata% code`; a path typed in the folder-browse filter; the two Settings › Search rows and switches.
- **Window preview (2026-12-07)** · `verify`. Checked live through the pipe (see launcher.md). With the real keyboard:
  arrowing fast (no flicker); the auto fallback on a small or 150 % screen; a monitor change while open; a plugin item
  with a window; an elevated window; whether a window on another workspace updates live.
- **Order in All (2026-12-07)** · `verify`. Settings › Search › Order in All: Move up / down, Alt+↑ / ↓ repeating
  with the focus kept, Reset to default, the notes (off, 0 rows, plugin off, not connected), and the launcher's sections
  following the new order at once (a hand edit of `search.sectionOrder` too).
- **The window in front, `#` (2026-12-07)** · `verify`. Checked live through the pipe on test windows (see launcher.md).
  With the real keyboard: `#` then `#3` ↵, `#float`, `#top`, Alt+Shift+3 while the launcher is open, `@3` then ↓ ↵;
  Explorer with many files, a zip, a share, This PC and a tabbed window (the active tab's folder); Duplicate this folder
  tiling next to the original; the VS Code rows; Toggle fullscreen, Minimize; Move to monitor; Settings › General's two
  switches (the home row on).
- **Open another / Restart as administrator on windows (2026-12-07)** · `verify`. Check by hand at home (needs admin):
  the second Enter on Restart (UAC first, then the app closes and comes back elevated with its arguments; Notepad with the
  hosts file), a declined prompt (nothing closed), Cancel on "Save changes?" (no relaunch, tray notification after 60 s),
  a browser, VS Code or Terminal with several windows, Open another on a normal and a packaged app (Terminal), and whether
  an elevated window shows `· administrator` and no rows from the unelevated launcher.
- **Calculator `=` (2026-12-07)** · `verify`. With the real keyboard: typing math in All (`12*7`, `200 + 15%`,
  `0xff in bin`) and whether the pinned row ever gets in the way of your own searches (about 30 common names with digits
  and operators are unit-tested and get none); Enter pasting nowhere but the clipboard, Ctrl+Enter into Notepad, a terminal and a browser field; the
  clipboard history entry (and none with history off); `ans` across several calculations; Hebrew keyboard layout
  (the launcher switches to English). Follow-up ideas: `asin`/`acos`/`atan`, factorial, octal, a degrees setting,
  remembering `ans` across restarts, unit conversions beyond bytes (time, length) if asked for.
- **Windows Settings pages `$` (2026-12-07)** · `verify`. On Windows 10 1809: the page names read from the Settings app
  (`launcher.log`), and a few pages per category opening the right page; renamed titles on 22H2+ at home; the UAC prompt
  for Disk Management and Windows Features; Run as administrator on a classic tool; a PC with `SettingsPageVisibility`
  or `NoControlPanel`; whether 3 rows in All feel right or crowd ordinary searches. Follow-up ideas: the rest of the
  Privacy pages and Windows 11 sub-pages if asked for; `ms-settings:` deep links with parameters (an app's own page).
- **Workspace composition and result numbers (2026-12-19)** · `verify`. Deployed at home. Verified the live
  Chrome picker and F1 list. Coverage includes
  `@`, `chrome @`, `#@`, `#@3`, `#@free`, window and whole-tab-window moves, Ctrl+digit results, independent
  hints and F1 › What’s new. Check with real monitors, extension tabs and physical Ctrl, numpad and AltGr.
  Try Ctrl+3 in results with Numbered results on (row three) and off (workspace three), then in Ctrl+K
  (action three either way). Earlier Ctrl+digit workspace checks assume the compatibility setting.
- **Open on a free workspace (2026-12-19)** · `verify`. Deployed at home for Application results via Ctrl+K
  then `free` or `chrome @free` in All and Apps. F1 prepares the search. Isolated checks cover follow, stay,
  occupied slots and pending launches. Try two monitors, a full group, a slow launch and a
  single-instance app. The foreground window variant is in the composition check above.
- **[Present mode audit](audits/present-mode.md) (2026-12-19)** · `verify`. Deployed at home.
  [Replay cases](audits/present-mode-replay.md) cover the original defects. Safe captions, UI actions, outcome
  handling, discovery, speaker controls, private view, preview, display safeguards and Zebar signals are in.
  Check physical input and mixed DPI as below. Include a plugin refusal, pause shortcut conflict,
  strict unplug and manual resume, the three bar actions, and a screen share with a first-time observer.
  All three builds verified at home with capture off. Check the actual captions during a demo.
- **Present mode (2026-12-07)** · `verify`. With the real keyboard and mouse: GlazeWM keys (Alt+H, Alt+3, Alt+R then
  L / Esc), holding a key (one press), the launcher's keys while it's open and Enter's outcome, Alt+Tab and Win keys,
  AltGr on a Hebrew layout; the tray item and the settings page; `top` and the three sizes; 125/150 % and mixed-DPI
  monitors; a GlazeWM restart while it's on; a meeting screen share; whether security software reacts to the hooks.
  The display choice: pick the shared display, then unplug and replug it (follows focus while missing), docking, mixed
  scaling; "Keep the lines until the next key" and a long fade (up to 60 s) during a real demo.
  Follow-up idea: teach Alt+drag only when GlazeWM can confirm the gesture.
- **Fuzzy search (2026-12-07)** · `verify`. With the real keyboard: `tfs base`, `tfs repos`, `*base tfs`, `^*base tfs`
  and a `*` query split between a favorite's name and its URL; the highlights (each word, title and URL), the `loose`
  chip, the "Try *…" row with the mouse; whether `*` rows feel too loose in All, and whether the suggestion threshold
  (0–2 weak results) is right.

- **Full speed whoever starts it (2026-12-07)** · `verify`. GlazeIndex and the launcher turn Windows' power throttling
  off at start (indexer.md, Quality of service). Deployed and checked on the work PC (the smoke check reads the
  launcher's log line each run). Still
  to check: a first walk (new drive or `--rescan`) stays light on the CPU, and the home PC (a CPU without efficient
  cores should show no change).
- **GlazeIndex: drives that come and go (2026-12-08)** · `verify`. Covered by unit tests only. With a USB drive
  formatted NTFS and turned on in Settings › File index: plug it in (the log says `indexing on` and its files are found),
  eject it from Explorer (no "in use" refusal; the log says it saved and let go), plug it in again (the snapshot loads),
  pull it out without ejecting (`the drive went away`), and change its letter in Disk Management (it restarts there).
- **Tab workspace actions (2026-12-05)** · `verify`. Bring and Move passed across monitors in Chrome, Edge, and File
  Explorer, including selection of a previously inactive tab. Check browser tab moves on the Windows 10 1809 guest.
- **Aliases for every kind (2026-12-07)** · `verify`. With the real keyboard: Ctrl+K › Add alias… on an indexed file, a
  folder while browsing, an Explorer tab, the active tab of a browser window, a window, a clipboard entry (it becomes
  Pinned) and a key in `!`; each alias then finds its target in All (the clip and the key too), the closed page's row
  opens it, a deleted file's alias doesn't show and Settings › Aliases says "not found"; the Filter box, Remove not found,
  the `>` Aliases command and the "Aliases for every kind of result" switch.
- **Workspace actions (2026-12-05)** · `verify`. On the existing ChatGPT App and Window results, try Bring to this
  workspace and Move to workspace from Ctrl+K. The picker includes both monitor groups. The same flows passed with a
  disposable Notepad window on the two-monitor setup, including Shift+Move staying on the source workspace.
- **Notification-area icon:** check Settings on click, all context menu actions, and the icon after restarting Explorer.
- **Opening through GlazeWM** (`glazeSignalMode`, `--ensure`): the home mode signal opened the launcher in the
  foreground (the smoke check checks the config's signal and `--ensure`). Check the physical Alt+Space key, cold start,
  and Esc out of a mode left on. Since 2026-12-08 one press toggles once (`SignalGate`): check a quick tap opens, holding
  Alt+Space for a second leaves it open, and a second press closes it.
- **Alt+Space opening late (2026-12-15)** · `verify`. Use the physical key for a day: a press while the PC is busy opens
  once and stays open (presses during a slow open are dropped), a deliberate second press closes it, and Alt+Space after
  Quit (tray) starts it through `GlazeSupervisor.exe --ensure` (`supervisor.log`). Then read `launcher.log` for
  `slow show:` lines (step times, UI-thread CPU, page faults), `(arrived N ms ago)` and `warmed up (unlock)`, and decide
  from them whether the slow opens need more (see Launcher bugs, "Slow opens").
- **English keyboard while open** (`switchToEnglish`): Hebrew → open → close with Esc and by clicking elsewhere; changing
  the language while open; the setting off.
- **Look and size:** the Refined Steel cut corners and the tab badge at 125/150 % scaling and on monitors with different
  scaling; Chrome's icon on the badge; fitting the window after a monitor change while open, and with a visible taskbar.
- **Keyboard and mouse:** Ctrl+J / N / P, sections (↑ ↓ skip headers), scope chips (Ctrl+Tab, prefixes, Backspace on an
  empty box), Ctrl+1…9, and the scope chip row's mouse wheel and edge hints with many chips.
- **Settings window** with the real mouse and keyboard: General (Change… for the hotkey, a key another program holds),
  Search & ranking (provider switches, section sizes), Files & folders (shortcut folders), Browser & tabs (favorites
  folders), Open with, Aliases, File index and Plugins pages.
- **Settings pages and search (2026-12-09)** · `verify`. The smoke check saw all 15 pages, and Settings search found
  the clipboard restart setting at home. Check the 15 pages with the mouse; the search box: Ctrl+F from any
  page (and while a hotkey field waits: it must not steal the key), typing, ↓ into the list and ↑ back, Enter and a click
  opening the setting focused and marked, Esc clearing then closing; with Narrator or NVDA (the box's name, the count read
  out, the hit rows and page headings); the rail scrolling at the window's smallest height.
- **Open with** through a Windows handler and through a rule with a real app; **Open shell here / in its folder** (also
  as administrator) on folders and files.
- **Browser tabs, site icons and favorites:** Chrome, several profiles, Edge with vertical tabs, fullscreen windows and
  collapsed tab groups, the live open-tab check on Enter, and `cache\` deleted after Quit.
- **Browser window profiles (2026-12-07)** · `verify`. Two Edge profiles and Chrome with several profiles: tab rows
  name the profile (`Edge tab (Work)`), a favorite of profile B with a window of A focused goes to B's window, and with
  no window of B opens a new B window on this workspace; InPrivate and Incognito windows show as such.
- **Tab subtitle search and Chrome profile badges (2026-12-11)** · `done`. Verified live Chrome and Explorer subtitle
  matches in All and Tabs and both Chrome profile photos in the corner badges. Tests cover the numbered fallback when
  the window reference can't identify a profile.
- **Find indexed files by partial path (2026-12-11)** · `done`. Verified a pasted folder chain and filename in All and
  Files, with and without a leading slash. The path fragment distinguishes files that share a name.
- **Background tab URLs from History (2026-12-07)** · `verify`. Rows gaining `≈ url` a moment after opening, `?` on
  shared titles, typing part of a background tab's address, Copy URL, an alias on a background tab, Chrome, and the
  Settings › Search switch (copies gone once it and "Detect open favorites" are both off).
- **Favorites in Recent (2026-12-07)** · `verify`. Turn on Settings › General › "Favorites in Recent", open a favorite a
  few times, and check it shows in Recent with its badge (and doesn't crowd out apps you use more); off by default.
- **Tab screenshots in the preview (2026-12-07)** · `verify`. Look at a tab, switch to another, open the launcher and
  select the first: its picture with "Edge · captured N min ago"; also after leaving the browser for another app; a
  window on another workspace; an InPrivate / Incognito window (never a picture); the Settings › General switch.
- **Explorer tabs** and `folders.openIn = tab`: a tab on a hidden workspace, two tabs with the same name, a network folder.
- **Shortcut folders** with a real folder of shortcuts, including one to an unreachable share (the launcher must stay quick).
- **Keys cheat sheet (`!`):** Enter on GlazeWM rows and `shell-exec` rows, entering `resize` mode, the Keys hotkey,
  `--keys`, and editing `config.yaml` while the launcher runs (the list itself is in the smoke check).
- **Clipboard history:** pasting into Notepad, a browser field and a terminal; a mouse click on a row; a password
  manager's private copy. **The SQLite store (2026-12-07)** · `verify`: a real screenshot (Win+Shift+S) and an image
  copied from a browser, pasted into Paint and a chat; Explorer Ctrl+C on files, then Enter pastes them into another
  folder; the history after a reboot; a long session reaching the size limit (the space shown on the Clipboard page goes
  down); the Clipboard settings page with the mouse (size unit, excluded apps, the Clear buttons).
- **Windows actions**, each for real: Lock, Sleep (on a Modern Standby PC: does Windows enter standby as after the power
  button?), Hibernate, Shut down, Restart, Sign out, Turn off screen, Empty Recycle Bin; and the supervisor at sign-out.
- **Plugins:** the installed VS Code 0.1.1 extension connected and published tabs and recent folders. Check `{` tabs
  across several windows (including folder names sharing a suffix), Focus tab, Close tab, opening a recent folder,
  Restricted Mode, and the plugin switch in Settings › Search.
- **The 2026-12-04 fixes:** fast typing then Enter runs the row shown first; the launcher no longer closes right after
  opening over the windows where it did (`launcher.log` says "deactivated while still in front; staying open"). The cause
  of that spurious deactivation is still unknown; if real apps still close it, it becomes a `bug` again.
- **Review fixes (2026-12-02):** Alt+Space and the workspace keys after a restart, a recent file on an offline share
  (the home screen opens at once without it), Enter on an Explorer tab right after start, a docking change while GlazeWM
  is slow to reload.
- **Supervisor:** a launcher that `--ensure` started during a restart wait is replaced (exit code 3).
- **Supervisor hardening (2026-12-08)** · `verify`. Unit-tested (crash timing, path matching); the pipe's server check was
  tried live against a running launcher. To check: with the supervisor running from `.glzr\launcher`, start a launcher
  from another folder (a dev build): the supervisor logs that it leaves it alone and waits, and starts its own once that
  one quits. A launcher that crashes right after every start (e.g. a broken settings file) gets one "GlazeLauncher
  stopped" notice after about 7 minutes and the supervisor exits; Alt+Space still starts it.
- **Restart notice and Start menu shortcut (2026-12-16)** · `verify`. Unit-tested (supervisor arguments, `RestartNotice`,
  the shortcut in `Test-Setup.ps1`); on the work PC a `debug:crash` was restarted and logged the notice (launcher.md,
  Is it running?). To check by eye: the "GlazeLauncher restarted" notification appears once after a crash (not after
  Quit, an update or a sign-in); Start menu / Windows Search finds **GlazeLauncher** with the launcher's icon; it opens a
  running launcher in front, and starts and opens a stopped one (then `supervisor.log` shows a new supervisor); the
  give-up message box's new text; Settings' taskbar button shows the new exe icon.
- **Windows:** Enter restores a minimized floating window; the window rescue when a new GlazeWM starts within 3 s of the
  old one dying.
- **Focus border (2026-12-05):** by eye on the Windows 10 1809 guest and here (the smoke check only checks that it
  surrounds a new focused window): a drag and a resize, a workspace switch, closing the window, a floating window over tiled ones, fullscreen and
  maximized, 125/150 % and mixed-DPI monitors, a DPI-unaware app; the rounded corners on Windows 10's square windows;
  Settings › General's on/off, thickness, corner radius and colour fields. On an existing install, the installer only
  turns GlazeWM's own borders off with `-ReplaceGlazeConfig`: check the office PC doesn't show both.
- **Tray icon (2026-12-05):** left click opens Settings; the right-click menu's Open launcher, Settings…, Keyboard
  shortcuts and Quit; the icon at 100/125/150 % and after an Explorer restart; on the Windows 10 1809 guest.
- **Workspace manager** with three or more monitors, and a merge onto a slot that already has windows (the smoke check
  checks each monitor holds only its own group's workspaces).

### Bar (`zebar.md` and `zebar-collector.md`, Known issues)

- **Bar workflows W9–W11 (2026-12-12)** · `verify`. Deployed 2026-12-12 (`dist\`, collector, `windows` in the installed
  `zpack.json`; backups `.before-bar-workflows-20261212-182504`); the collector side passed live. After a Zebar restart
  (tray → Exit, start again), with 1, 3 and 4 monitors and the
  screen profiles you use:
  - W9: fill a narrow bar with workspaces, Alt+N to the last and back to the first; the shown one stays in view, a
    faint fade marks the clipped side, the wheel over the strip scrolls it sideways; a manual scroll stays while
    metrics update; at 125 % and 150 %, icons on and off, after a display resize. Settings → Workspaces off = as before.
  - W10: right-click a workspace (and Tab to it, then the Menu key / Shift+F10): the picker opens under it on that
    monitor without switching workspace; filter, ↑ ↓, Enter focuses (a minimized and a floating window too); the same
    workspace again closes it, another one reopens for that one; Esc, ×, Backspace; an empty workspace; GlazeWM paused or
    restarting. Left-click still switches. The count badge on and off; Narrator reads "Microsoft Edge (2 windows)".
  - W11: hover a CPU / RAM / GPU / Storage / Network process row and Tab to its button; Show windows for an app window
    process, a browser worker (no windows of its own → All windows for this app), a process that exits before Enter, an
    elevated app, a service, a GPU row (by name). Nothing ever closes or changes.
  - The Settings popup's Workspaces section; idle CPU of the bar unchanged (no new timers).

- **Network internet badge (2026-12-11)** · `verify`. Deployed and verified the online collector feed. In Graph and
  Compact, check the badge while Wi-Fi or Ethernet
  stays connected through an internet outage and recovery. Turn off **Settings → Network → Show internet status
  on the bar** and verify that the badge disappears and the preference survives a restart.
- **Accessibility (2026-12-08)** · `verify`. After a Zebar restart: Tab into Settings and the clock's format field shows
  the same glow ring as the buttons; hovering Paused (Alt+Shift+P) and the resize-mode button (Alt+R) shows its tooltip.

- **2026-12-07 polish** · `verify` · 2026-12-07. Deployed 2026-12-08 (`dist\` and the collector). After a Zebar restart: a
  Storage or Network tab switch resizes the popup; CPU, RAM and GPU follow a History change made while open; Settings
  saves, deletes a profile and shows an error in red. (`collector.log`'s process-list damage is in the smoke check.) A
  headless harness showed identical screenshots and DOM before and after.
- **Shared process tables and the Storage / Network tabs** · `verify` · 2026-12-05. In Storage and Network: the
  Drives / Adapters and Processes tabs, the popup resizing when switching (and reopening on the last tab at the right
  height, one drive included), Total / Read / Write, sorting, the Read / Write tooltips, the ⓘ caveat. In CPU, RAM and
  GPU: Now / Avg / Peak and sorting (GPU's Dedicated column too). Clock's tabs after the move to the shared component.
  Checked only in Edge mockups and on the live endpoints.
- **Single-drive Storage graph** · `verify` · 2026-12-05. Apply the widget-only 1.0.3 update on the offline
  Windows 10 1809 VM and open Storage Activity with one drive. The graph should be about 67 logical px high.
  Headless Edge matched the six-drive reference and verified two-drive, narrow, and scrolling layouts.
- **Screen profiles:** dock to three screens and back (a new setup starts as a copy of the current one, the switch
  timing), and Delete in the live Settings popup.
- **Graph / Compact:** the Settings selects in the live popup, mixed modes, a second monitor.
- **Refined Steel on the live bar** with more drives and real busy time; the storage popup with many drives; Wi-Fi link
  speeds in the network popup.
- **Battery card** on the laptop; the **tiling direction** checkbox hiding and showing it.
- **Battery from the collector (2026-12-15)** · `verify`. After restarting Zebar: the card matches Windows' battery
  flyout, also after a sleep and resume; plugging in and unplugging switch it to charging (bolt, time to full) and back
  (time left) within a second or two; a charge limit shows "plugged in, not charging".
- **Monitors:** a new monitor gets a bar within about 4 s; popups and their toggle on the second monitor's bar; the
  clock popup's placement and its chime.
- **Review fixes (2026-12-02):** a popup that crashed reopens with one click, a GPU driver reset, hiding a drive while
  another is unplugged.
- **Small and narrow screens:** what should drop out first on an even narrower screen; popups clamped shorter than their
  design height (the CPU popup wants 780 px); the CPU heatmap with many logical CPUs.

### Installer and GlazeWM (`installer/README.md`, `glazewm.md`)

- **A clean offline install** · `verify` · updated 2026-12-19. The [offline desktop probe](../installer/README.md#offline-desktop-probe)
  passed twice on the separate clean 1809 VM, including a checkpoint restore. The evaluation reports
  an expired license. Use licensed media for release acceptance. Follow the [clean-machine test](../installer/README.md#clean-machine-test)
  on a fresh Windows 10 1809 checkpoint (no network, Basic Session) and on Windows 11, ending each step with
  `diagnostics\Check-GlazeInstall.cmd` and `diagnostics\Smoke-Check.cmd`: the full bundle with missing prerequisites, sign-in startup, Alt+Space, the
  workspace keys, the bar's popups, the launcher-only and widget-only updates, `-Reconfigure` and the uninstall (a file
  created after the start in search, GlazeIndex's unprivileged journal read on 1809, is in the smoke check). Force a failed start once
  to see the rollback. The 1.0.8 bundle (2026-12-08, real prerequisites) passed every check short of installing; the 1.0.5
  retry worked on the existing 1809 VM.
  - `done` · 2026-12-19. The 1.0.9 test build passed offline 1809 installation with trust repair,
    reboot, sign-in, keyboard, indexing, clipboard, CPU and clock popup checks, default uninstall,
    non-elevated reinstall and `-RemoveVendorApps`. Fixed false failures for an empty GPU list and
    GlazeWM's UIAccess path. Both diagnostics passed after reboot and reinstall. Restored the checkpoint.
  - `verify` · Repeat on licensed 1809 and Windows 11 including per-package UAC, browser/editor
    integration, component upgrades, reconfiguration, rollback and explicit user data removal.
- **Office installer transfer** · `verify` · 2026-12-20. GitHub Releases replace the old container transfer for installer delivery.
  The [1.0.9 Setup Test 5 prerelease](https://github.com/mihaelfi/glazewm-additions/releases/tag/v1.0.9-setup-test-5) includes the full installer ZIP,
  SHA-256 and source notices. Follow the [office download instructions](../installer/README.md#transfer-the-installer-through-github-releases).
  Verified the three downloaded assets against the local originals. Office download and licensed offline acceptance remain pending.
- **Uninstall, reconfigure and the VS Code extension (2026-12-07)** · `verify`. On a test PC or VM:
  - `Uninstall.cmd -Component Bar`, then `Index`, then everything: files gone, user data kept, GlazeWM's config moved
    aside, the sign-in entry removed.
  - Everything with `-RemoveUserData`.
  - `-RemoveVendorApps`: the MSIs uninstall after one approval each.
  - `-Reconfigure` turning the bar off and on again: Zebar's startup list, the GlazeWM commands, the bar back after a
    reload. Indexing on, and the extensions on and off.
  - `deferred` · 2026-12-20. VS Code remains experimental. Full builds omit the VSIX. Revisit shipping after evaluating the feature set and testing the dedicated component.
- **The browser extension from setup (2026-12-07)** · `verify`.
  - `done` · 2026-12-19. Rotated to browser 0.3.0, verified CRX signing and keyless packaging,
    narrowed policy eligibility and checked the live host with disposable Chrome and Edge profiles.
  - `done` · 2026-12-20. Saved an offline 1809 browser checkpoint with Chrome and Edge before Glaze.
    Both use the manual path. Test automatic Edge deployment on an approved domain PC.
  - `verify` · Migrate the two regular Chrome profiles at home, review their capture exclusions and
    retire the temporary old host origin. Arrange an approved offline recovery backup for the signing key.
  - [Office Claude checklist](audits/standalone-installer/office-browser-check.md) · confirm approval for
    the new ID, test first install and offline update separately in each browser and migrate old profiles.
  - A workgroup PC: the Load unpacked steps.
  - An eligible IT-approved test PC with applicable policy: the extension installs, connects and updates.
  - A blocking policy, reported in `-PlanOnly`.
  - `-BrowserExtension Edge` after `Edge,Chrome`: Chrome's registration goes.
  - `None`: the folders go.
- **A downloaded ZIP and slow PCs (2026-12-07)** · `verify`.
  - A release ZIP that came through a browser or mail, extracted without Unblock: no security prompt appears when the
    apps start. (That `Install.cmd`'s unblock step clears the mark is in `Test-Setup.ps1`.)
  - A PC whose Group Policy allows only signed scripts: the message, and no PowerShell error.
  - On the slow 1809 VM, the "Still waiting" lines, and a startup that takes over 60 s finishing without a rollback.
- **`Build-Release.ps1` at home (2026-12-07)** · `verify` · updated 2026-12-08. With `npm ci`: the ZIP, its `.sha256`,
  `bundle.json` naming a clean commit of both repositories, and `New-Bundle.ps1` printing no build-path warning. Checked
  on the work PC with a registry mirror and the real WebView2 and VC++ installers (1.0.8, 2026-12-08), in PowerShell 7
  only. The ZIP step is now `New-ReleaseZip` (`Compress-Archive` in Windows PowerShell 5.1 dropped hidden files), tested
  in `Test-Setup.ps1` under 5.1.
- **Zebar bar centred on the air-gapped PC** · `verify` · 2026-12-06. GlazeWM managed the bar because the installer's
  template lacked the `zebar` ignore rule (`glazewm.md`, change log). Installer 1.0.6 adds it. On the air-gapped PC:
  apply an update, check that `-PlanOnly` lists the rules and that the backup appears, then sign out and back in several
  times, running `diagnostics\Smoke-Check.cmd` after each sign-in (it fails when a bar isn't at its monitor's top edge
  or GlazeWM manages it).
- **Installer accepts administrators** · `verify` · 2026-12-07. Since 1.0.6, setup no longer refuses an administrator
  token, only an account other than the desktop's (installer/README.md). On the air-gapped PC, run an update without the
  hand edit and check that it installs. On a PC with UAC on, check the warning after "Run as administrator".
- **Borderlands 2 fullscreen compatibility** · `verify` · 2026-12-04. The live config ignores `Borderlands2`, and
  GlazeWM accepted the reload. Check a fresh game launch.

## Launcher

**[Tray and Settings discovery](audits/launcher-discovery.md)** · 2026-12-19 · Audit complete.

- **Present mode command** · deployed at home. All and Commands show the requested state, Ctrl+K configures it.
  Check the overlay, tray and Settings together during a demo.
- **Launcher settings in ordinary search** · deployed at home. All and Commands offer one configuration
  result using the 99 indexed controls, 17 providers and named plugins. Verify with a connected plugin.
- **Help route mismatches** · fixed for the audited queries. F1 opens the relevant switch even for disabled features.
  Clipboard clearing goes to the existing confirmation workflow. Collect more phrases from new users.
- **Incomplete F1 queries** · deployed at home, 2026-12-19. `turn off` lists switches with enabled ones
  first, `turn on` reverses that priority. Verified both directions in the installed launcher.
- **Frequent reversible actions** · proposed. Evaluate showing hints again, window previews and the focus border.
  Keep bulk or destructive changes behind review and confirmation.

**[Office release 8b42967 audit](audits/8b42967/README.md)** · 2026-12-19 · Launcher and widgets deployed at home. Installer verified in plan-only mode.
The original [replay cases](audits/8b42967/evidence.md#replay) describe the earlier office release.
`launcher.Tests/ReleaseAuditTests.cs` exercises the new behavior with synthetic data.

- [A1 Private results](audits/8b42967/fixes.md#a1-private-results) · implemented. Check real browser identity and private tabs on the office PC.
- [A2 Durable changes](audits/8b42967/fixes.md#a2-durable-changes) · implemented. Simulated repeated failures, replacement pin, retry and reopen.
- [A3 Learning controls](audits/8b42967/fixes.md#a3-learning-controls) · implemented. Optional diagnostics, pin-preserving reset and separate erase.
- [A4 Clipboard retention](audits/8b42967/fixes.md#a4-clipboard-retention) · implemented. Check interactive cancellation in a disposable VM.
- [A5 Query identity](audits/8b42967/fixes.md#a5-query-identity) · implemented. Full-query pins and latches, older prefix review.
- [A6 File sort](audits/8b42967/fixes.md#a6-file-sort) · implemented. Explicit sorts take precedence, with a ranking explanation.
- [A7 Tab identity](audits/8b42967/fixes.md#a7-tab-identity) · implemented. [Home check](audits/8b42967/README.md#local-desktop-check)
  passed for Terminal vs a Chrome tab and a known-profile tab pin. Still check two office profiles with the same Copilot URL.
- [A8 Project resume](audits/8b42967/fixes.md#a8-project-resume) · implemented. Check slow launches with real Explorer and VS Code.
- [A10 Discovery](audits/8b42967/fixes.md#a10-discovery) · first vocabulary pass implemented. The F1 learning route
  now reveals Reset and Erase with the switches. Verified on the home desktop at both window sizes. Collect fresh questions before another pass.
  The original held-out top three remains 25/36. Keep offers off by default until 33/36. Then trial one optional Ctrl+K suggestion.

Architecture note: many of the ideas below are "do something else with this result". Build those on the **result
actions** mechanism (Ctrl+K, `ResultActions.cs`) instead of adding a new key combination per feature, and keep each
source of results as its own provider. The launcher should stay a thin core (query, ranking, UI, actions) with providers
and actions around it.

### Foundations

- **Window backend without GlazeWM** · `idea` · M. The launcher already starts and finds apps without GlazeWM.
  Put window listing and focusing behind one interface with two backends: GlazeWM IPC, and plain Win32
  (enumerate top-level windows, restore if minimized, bring to front). Decide per feature what it means
  without workspaces (for example, `@N` and GlazeWM commands hidden; focusing an open window restores it).
  Useful for people who don't run GlazeWM.

### Navigation, scopes and settings

- **Settings from the launcher** · `verify` · 2026-12-19. Try `focus border colour` in All, Commands and F1.
  Deployed at home. See [Tray and Settings discovery](audits/launcher-discovery.md).
- **Settings window, Workspaces page** · `idea` · S. A read-only overview (the user's choice): each monitor with its
  group and workspaces, a Sync now button, and the settle watch on/off (needs a setting in `WorkspaceManager`).
- **Search page: editable scope prefixes** · `idea` · M. Change a built-in prefix (`?` to something else). Makes
  `Scopes.List` settings-driven: validate one printable character, unique, not `@`, `*`, `#` or a plugin's prefix
  (`PluginParser.TakenPrefixes` follows), and keep the placeholders, home footer, section hints, Keys cheat sheet and the
  Search page's prefix column in sync. (The provider order half was done 2026-12-07.)
- **Folder browsing** · `idea` · S each: remember the last sort, show hidden items on request. (Browsing to a typed path
  was done 2026-12-07 with "Paths and environment variables".)
- **Everyday language** (roadmap S1–S4) · `done 2026-12-12`, see Check by hand › Everyday language · L. Help reads
  everyday questions (25/36 unseen phrasings in the first three, every dev one first); "How to…" in All is built but off
  by default because the holdout gate (33/36) isn't met. Follow-ups (launcher.md, Tests › Feature-search benchmark):
  - **More vocabulary from new labeled phrasings** · `idea` · S. Ten holdout misses need words the catalog doesn't have
    ("saved web pages", "spreadsheets", "remind me", "half the filename", "at the top"…). Add new synthetic `dev`
    phrasings for those meanings (never the holdout lines), extend the intents, rerun both baselines; turn the offer on
    by default only once holdout reaches 33/36 with 0 intrusions.
  - **"Which key does X?" goes to Keys** · `idea` · S. A question about a feature's shortcut ("which key combination
    moves the focused window") opens the Keys list filtered to the matched feature's words, not the feature.
  - **File-type families for `file.extension`** · `idea` · S. "spreadsheets", "images", "archives" → their extensions,
    for Help and for a prepared `?*.xlsx` filter.
  - **Benchmark live from the pick log** · `idea` · M. With the user's consent, count how often Help's first row was
    the one opened (ids only), as the roadmap's P-track wants; nothing leaves the PC.
- **Desktop workflows** (roadmap W1–W8, `codex/launcher-design`) · W1–W7 `done 2026-12-12`, see Check by hand ›
  Desktop workflows; W8's decision record `done 2026-12-12` (plugins repository `docs/adapters.md`). Next: a **Visual
  Studio adapter** (VSIX with solution folders, documents and focus) · `idea` · L, then a **JetBrains plugin** · `idea` · L,
  as the record orders them; W6's **Open changed file** (the editor checks the file stays inside the checkout) · `idea` · M;
  W7: pages from the launcher's own tab reading once it can tell a tab's profile · `idea` · M.
### Result order

- **[Learning audit](audits/launcher-learning.md) (2026-12-19)** · `done`. Six paired synthetic replays,
  Copilot regression cases and measurement checks. Keep personal usage data out of Git.
- **Measure visible results and show Ranking statistics** · `done 2026-12-19`. Settings, regular search,
  F1 and the text report show top-three results, unknown ranks, extra characters after settling and
  displaced winners on longer text versus refreshes. Historical rows cannot supply the new comparisons.
- **Compare learned and legacy order** · `done 2026-12-19`. Same provider output and picks, separate
  holds, no display changes. Requires optional diagnostics. See the [audit](audits/launcher-learning.md).
- **Ranking statistics at home** · `deployed 2026-12-19`. Verified the live diagnostics switch is on
  and the log migrated intact. Check the paired results after ordinary use.
- **Check ambiguous choices at work** · `verify`. With diagnostics enabled by the user, try the real
  Edge tab and desktop app. Check the paired counts and displaced results in Ranking statistics before
  trying any promotion changes. Split preferences should keep both destinations reachable.
- **Distinguish action outcomes** · `idea`. Separate focus, launch and move. Compare workspace picker
  launches with direct `@free` without learning the workspace filter as a query.
- **Legacy diagnostic cleanup** · `idea` · S. Offer to clear old diagnostic text without erasing pins,
  query preferences or usage. The current general erase action removes all of these.

Stage 1 (learning what is picked for what is typed, the pick log and the report) was built 2026-12-09 (see Check by hand
and launcher.md). The next stages wait for a few weeks of the pick log (`debug:ranking-report`):
- **Stage 2: context** · `idea` · S–M. Time of day (a smoothed 24-hour histogram per item, weekdays and weekends apart,
  only after 8+ picks, up to +8) and sequence (what usually follows the last pick within 10 minutes, or the window in front
  when the launcher opened; up to +10), both full on an empty box and fading out by about 4 letters, so the home screen's
  Recent becomes "suggested for now". Needs sufficient optional diagnostics, including hour, weekday and previous-pick columns.
- **Stage 3: an on-device learned blend** · `idea` · M. About 12 signals per result (tier, use, typed-text score, recency,
  time of day, sequence, open window, source) weighted by a small model trained online on the user's picks; only after
  200+ picks, and only within ±30 of the Stage 1 score. Only if the report shows room left.
- **Tuning from the log** · `idea` · S. Replay the log to tune the half-lives, the 1.5 credit and the latch count; use
  the Ranking statistics page to inspect aggregate outcomes. Prior logs cannot reconstruct full candidate lists.
- **Files in dependency and build folders rank lower** · `done 2026-12-12` · S. `cot` made `node_modules\…\Cottage.js`
  the top hit above the Copilot window; such files now come after everything else (Search & ranking, on by default, with
  an editable folder list). Watch whether `bin`/`dist`/`build` hide a file you wanted (type the folder's name or turn it off).
- **Rank a result lower or higher** · `done 2026-12-21`, see Check by hand · M. The user wanted the Outlook web mail to
  beat the Outlook desktop app without excluding the app. Ctrl+K › Ranking › Rank lower / Rank higher / Always last /
  Reset rank moves a result by whole match levels in every typed search; Settings › Search & ranking › Ranking
  adjustments lists them. Follow-up ideas: a direct key for Rank lower (none free that's obvious); per-text adjustments
  (today Pin first for 'text' covers "first for this text"); showing the adjusted level as a small mark on the row.

### Actions on results

- **Consistency and discovery** (the 2026-12-09 consistency audit's top 15 and roadmap D1–D4) · `done`, see Check by
  hand › Consistency and discovery · L.
  One commit per item, decisions agreed with the user 2026-12-12: an optional setting for consistent chords and a fixed
  Ctrl+K order (off by default), F1 opens a searchable Help, This window / Actions / Help buttons on by default,
  "Recently opened" items hidden through a launcher list, clipboard Pin renamed Keep. Done so far: stable action IDs,
  glyphs and confirm wording; one key table (`LauncherKeys`) for the key handling, the Keys list and the footer; Ctrl+C, Ctrl+Shift+E/C/V; the consistent-shortcuts setting; known folders' actions; window rows like `#`, Copy name, env aliases, command keys; `@N` for every kind; Remove from Recent; Pin to Home and clipboard Keep; plugin parity (detail, shifted, window actions on extension tabs); one set of verbs and chip names; status rows; the settings that had no control; the feature catalog; This window / Actions / Help buttons; searchable Help on F1; coverage test and point-of-use hints; Open folder with ›.
  Left for later (from the same audit and roadmap):
  - **Close tab from the launcher** · `idea` · M. Tab results (`^`) have no Close tab. Browser tabs could close
    through the extension; Explorer tabs and tabs without it would need UI Automation on the tab strip.
  - **A running `.exe` or app `.lnk` knows it's running** (audit F3.5) · `idea` · M. A file result always starts a new
    instance; it could focus the running window like the app result does, with Ctrl+↵ for another one.
  - **File preview** (audit F3.10) · `idea` · M. The preview pane shows windows, tabs, clipboard entries and plugin
    pictures, not files; images and text files could reuse the picture and text previews.
  - **Plugin query rows through the matcher** (audit F4.4, F8.3) · `idea` · S–M. Query-mode rows score `900 − 40·i` and can
    top every built-in; clamp them, or let a plugin give a score or quality per item (protocol: optional field).
  - **One penalty table for subtitle and keyword matches** (audit F4.7) · `idea` · S. Today −30 / −40 / −60 in several
    providers; one table in `Search.cs` with tests. Changes the order, so behind a check of the pick log first.
  - **Plugin-declared settings and timeouts** (audit F8.5) · `idea` · L. Already under Plugins as "a plugin describing its
    own settings".
  - **Aliases for query-mode plugin items** (audit F8.7) · `idea` · M. They work only when the plugin answers for the
    alias text; the launcher could keep the item it saw and offer it for the alias.
  - **Settings window label verbs** (audit F5.5) · `idea` · S. "Show / Keep / Offer / Draw / Detect / Act on" for similar
    switches; one verb per kind of setting. Wording only, but many labels and SettingsIndex entries move together.
  - **A "Recent memory" setting** · `idea` · S. Skipped: half-lives are stored per row in `ranking.db`, so a setting
    would apply only to new uses; belongs with Result order › Tuning from the log.
  - **`@N` for plugin items and web search** · `idea` · S. Left out: a plugin item has no target the launcher can place,
    and a web search opens in the browser's existing window.
  - **Discovery trial** (roadmap D5) · `idea` · S. Proposed, not run: seven tasks read aloud to someone who hasn't used
    the launcher (move this window to 3; open Downloads in Terminal; copy a file's path; pin an app to Home; find the
    clipboard entry from this morning; open a file on workspace 2 and stay; change the launcher's width), 60 s each,
    once mouse-only and once keyboard-only, at 560, 640 and 720 DIP. Note the path taken, any wrong action run and
    whether This window / Actions / Help or F1 was used. Target: 6 of 7 unaided per pass and no accidental runs; anything
    missed becomes a hint, a catalog row or a wording change.
- **Restart as administrator: the working folder and other instances** · `idea` · S. The relaunch starts in the exe's
  folder (another process's current folder needs `PROCESS_VM_READ`), so relative paths in its arguments may break; and a
  single-instance app with an unrelated process of the same exe still running may take the elevated start itself.
- **Aliases for plugin searches kept out of All** · `idea` · S. A plugin search with `sectionSize` 0 isn't searched in
  All, so its items' aliases need its prefix; `PluginSearchProvider` could implement `IAliasTargets.AliasResults` for
  `list` searches (the launcher has their items).
- **Text entry for other actions** · `idea`. The text-entry action level built for aliases (`ResultAction.Input`) could
  serve web search or "Rename" style actions.

### Context: the window that was active when the launcher opened

Built 2026-12-07 (`#`, Alt+Shift+N in the launcher, the `@N` row, the home row; Explorer's folder and selection): see
Check by hand. Follow-up ideas:
- **Re-read Explorer's selection while the launcher is open** · `idea` · S. It's read once when the launcher opens.
- **More context kinds** · `idea` · M. A browser in front (copy the page's URL, open it in the other browser), VS Code in
  front (its folder), a terminal (its folder).

### Window preview

Built 2026-12-07 (see Check by hand). Follow-up ideas:
- **A strip for apps with several windows** · `idea` · S–M. Today a running app previews the one window Enter focuses
  ("1 of 3"); small thumbnails of all of them (up to 4) was the other option offered.
- **A card for windows DWM can't show** · `idea` · S. A window DWM refuses or a minimized stub shows no preview; a card
  with the app's large icon and the title could stand in.
- **Mouse hover** · `idea` · S. The preview follows the keyboard selection only; hovering a row could preview it too.
- **Tab screenshots: no window flash** · `idea` · S. A background tab's picture is fetched like a plugin's, so its
  window shows for a moment first; pictures already in memory could be shown at once.

### New result sources (providers)

- **Recent searches: follow-ups** · `idea` · S each. A setting to also keep searches left in the box when the launcher
  closes (abandoned searches); ↑ in an empty box recalling the last search, shell-style (the user chose to leave ↑ as it
  is for now); pinning a recent search so the limit never removes it.
- **Processes `&`: follow-ups** · `idea` · S each. Built 2026-12-23 (see Check by hand). Ideas: a column choice or sort
  key (memory first, `&sort:mem`); disk and network per process from the collector's I/O list; a "not responding" marker
  (`IsHungAppWindow` on its windows); suspend / resume; set priority; the windows GlazeWM doesn't manage (tray apps) for
  Enter and Show its windows; an elevated helper (UAC) to end an elevated process, as Restart as administrator does.
- **Paths and environment variables: follow-ups** · `idea` · S each. Expand `shell:` names (`shell:startup`) as Win+R
  does; list a server's shares for `\\server\` (`NetShareEnum`, in the background); let the user add names to the secret
  rule if a variable slips through; Tab to complete a typed path into the box (Tab moves the selection today).
- **IDE plugins: Rider and Visual Studio** · `idea` · M each. The plugin protocol ([`plugins.md`](plugins.md)) and the
  VS Code extension (in [`mihaelfi/glazelauncher-plugins`](https://github.com/mihaelfi/glazelauncher-plugins)) are done;
  the other IDEs would follow the VS Code extension's pattern in the same repository.
- **Plugin protocol, later versions** · `idea`. From the spec's "Reserved for later": text-entry actions (a text field like
  Add alias…), submenus and drill-down results, more base types (`command` for a GlazeWM command, `app`), icons as data, a
  plugin's own home-screen section, a plugin describing its own settings. Also: a Settings button to open the plugins folder.
- **Keys cheat sheet follow-ups** · `idea` · S each:
  - **WorkspaceManager and `GLAZEWM_CONFIG_PATH`.** The cheat sheet honours GlazeWM's config-path override; the workspace
    sync still writes `%USERPROFILE%\.glzr\glazewm\config.yaml` only.
  - **GlazeWM's `general` commands.** `startup_commands` and the window rules aren't keys, but a "what runs at start"
    view could reuse the parser.
- **Shortcut folder follow-ups** · `idea` · S each:
  - **"Open shortcut folder" command / "Add to shortcut folder" action.** The older launcher had both; here you add
    shortcuts in Explorer.
  - **Run as administrator keeps the shortcut's arguments.** Today it runs the target exe; `runas` on the `.lnk` itself
    would keep its arguments and working folder.
- **GlazeIndex follow-ups** ([`indexer.md`](indexer.md)):
  - **Two users on one PC** · `idea` · S. The pipe name is machine-wide, so only one user's GlazeIndex runs; a name per
    session (and the launcher asking for it) would fix it.
  - **Path lookups without a full scan** · `idea` · M. `Index::resolve` and `children` scan every entry (a few ms on C);
    a child index would help the space map.
  - **Snapshot checksum** · `idea` · S. Structural checks catch truncation, not bit flips; a checksum changes the format
    (one walk after the upgrade).
  - **Verify the pipe's server (launcher half)** · `ready` · S, for the launcher batch. GlazeIndex's side is checked
    (2026-12-08, indexer.md): it claims the name first-instance-only and its DACL admits only SYSTEM and this user (a test
    reads it back). Left: the launcher trusts whoever serves the pipe. Before sending a request, call
    `GetNamedPipeServerProcessId` on the connected handle and accept the server only if its image path
    (`QueryFullProcessImageName`) is the GlazeIndex.exe the launcher would start (`fileIndex.exePath`, next to the
    launcher, or `%LOCALAPPDATA%\Programs\GlazeIndex\`); otherwise drop the reply and log it once. That covers squatting
    while GlazeIndex isn't running and a same-user process adding its own pipe instance while it is.
  - **exFAT and ReFS drives** · `idea` · M. Today only NTFS; the folder walk already works there, changes would need
    `ReadDirectoryChangesW`.
  - **Ranking from use** · `idea` · S. Frecency already lifts opened results in the launcher; GlazeIndex could also learn
    which folders are opened and boost their contents.
  - **The measuring probe out of the default build** · `idea` · M (2026-12-07 review). `index-probe` (`probe.rs`, 40 KB,
    its own Win32 declarations and an older scoring) builds with every `cargo build`; move it behind a feature or to
    `examples/`, or delete it now that its numbers are in `indexer.md`. The user decides.
  - **Remove the service-mode leftovers** · `idea` · S. The refusal of `--service` and similar flags (`main.rs`), the
    one-time settings import (`run.rs`, `engine.rs`) and "Moving from the service" in `indexer.md` can go once no PC
    still has the old service's settings.
  - **Split `indexer.md`** · `idea` · M. Its decisions and dated history outweigh the current state; move them to
    `indexer-history.md`.- **Explorer windows GlazeWM doesn't manage** · `idea` · S. Only managed windows are listed (as for browsers), so a
  floating-ignored Explorer window or one with GlazeWM down is missing.
- **Browser follow-ups:**
  - **Firefox bookmarks** · `idea` · M. `places.sqlite` (copied like History) holds bookmarks and titles; it needs its own
    reader and opening rules (`-P <profile>`), and Firefox tabs aren't readable yet (see below).
  - **URLs of background tabs, Firefox** · `idea` · L. UI Automation only gives the active tab's URL and only Chromium
    browsers; background tabs' URLs are now guessed from History by title (2026-12-07). The Edge and Chrome extension (plugins
    repository `browser/`, built 2026-12-07) gives every tab's exact URL there; Firefox would need its own extension.
  - **Favorites' open badge from guessed URLs** · `idea` · S. `FavoriteStatus` still matches background tabs by title;
    the History guess (`TabUrls`) could make more badges certain.
- **Clipboard history follow-ups** (images, pins, excluded apps, ranged clears and the size limit were built on
  2026-12-07, and rich text and the preview pane the same day; see `launcher.md`):
  - **Restart warning** · implemented in source 2026-12-19 (A4). Test with temporary history on a VM. Manual
    deployments still need a retention check before quitting the launcher.
  - **Safe HTML in the clipboard preview** · `idea` · M. An entry with only HTML (browsers, VS Code) previews as plain
    text. A small converter from a safe subset of HTML (bold, italic, links as text, lists, headings, tables, `pre`,
    colours) to a WPF `FlowDocument` would show it formatted without a browser engine; never scripts or remote images.
  - **Scrolling the clipboard preview** · `done 2026-12-16` (with the mouse: the preview's text takes the wheel and can be
    selected; see Check by hand). Left: keys to scroll it without the mouse (↑ ↓ with any modifier move the selection
    today, so it needs another key).
  - **Keyboard selection in the clipboard preview** · `idea` · S. Selecting is mouse-only (the keyboard stays in the
    search box); "Copy line N" or "Copy lines N–M" actions, or a key that selects the matched words, would cover the
    keyboard.
  - **Paste with another key** · `idea` · S. (Paste as plain text was built on 2026-12-07.) Some terminals paste with Ctrl+Shift+V; a per-app paste key
    (by process name) or a "Type it" action (`SendInput` with Unicode characters) would cover them. An elevated window
    can't be typed into by a normal program at all; the text stays on the clipboard for a manual paste there.
- **Older ideas:** user-defined script commands (JSON), per-workspace "default apps". Both `idea`.
- **Speech to text in the launcher** · `idea` · M–L · 2026-12-07 (user idea). Dictate the query (or text to paste)
  instead of typing it. Needs a choice of engine (Windows' own speech recognition / `Windows.Media.SpeechRecognition`,
  or a local model) that works offline on the semi-closed work network, a key to start and stop, and what happens to the
  text (a query, or pasted like a clipboard entry).
- **Fuzzy search follow-ups** · `idea` · S each (after the 2026-12-07 words-in-order and `*` work): tolerate one wrong
  letter per word (`cntoso` → Contoso); let words split between a title and its URL also without `*` if `*` turns out to be
  needed for that often; a settings switch for the extra rows `*` shows.

### Launcher bugs and review follow-ups

- **Connecting a second monitor on the left breaks the workspaces** · `done` 2026-12-24 · M. All groups pointed at
  monitor 0 on one monitor, which ran GlazeWM through all 60 workspaces (`launcher.md`, change log 2026-12-24).
- **GlazeWM keeps a window "being dragged" after a drop on a monitor without a workspace** · `idea` · S · 2026-12-24.
  `handle_window_moved_or_resized_end` (3.10.1) fails with "No workspace." before it clears the drag, so the window stays
  floating and visible on a hidden workspace, and `set-tiling` doesn't help. Dragging it again should clear it. The launcher
  now prevents the state that causes it; it could be reported to GlazeWM together with the workspace cascade above.
- **Retire the browser extension's old ID at home** · `idea` · S · 2026-12-24. Both Chrome profiles now run 0.3.1 under
  the new ID, so the host no longer needs to accept the old one: re-register with `Register-Host.ps1 -Browser Chrome`
  (`plugins.md`, change log 2026-12-19).
- **Browser extension in the Chrome Web Store, unlisted** · `idea` · M · 2026-12-24. The user asked for automatic
  installation. Chrome installs an off-store CRX only through policy on a managed PC. An unlisted listing would give one
  click per profile and automatic updates. Needs a developer account, a review, a privacy policy, and possibly a new ID in
  the host's `allowed_origins`.
- **YamlDotNet 18.1.0 has a known vulnerability** (GHSA-r5w3-c3gf-w53h) · `bug` · S · 2026-12-24. A crafted YAML file can
  crash the process; the launcher only reads the user's own GlazeWM config with it. Fixed in 18.1.2: update
  `GlazeLauncher.csproj` and run the launcher tests.
- **Re-sign the browser extension's CRX for 0.3.1** · `idea` · S · 2026-12-24. The signed 0.3.0 file no longer matches the
  folder. Needs the user's private key. Then update the docs that still name 0.3.0 (`installer/README.md`, `plugins.md`,
  the W3 line above, `audits/standalone-installer/`) and give the office the new SHA-256.

- **Slow result rows (performance check 2026-12-14, fix 1)** · `done` 2026-12-15 · M. A keystroke took 85–165 ms and
  about 90–120 ms of launcher CPU, almost all WPF rebuilding the rows. Rows are now updated in place and keep their
  containers, the tooltip and the profile badge are built on demand (`launcher.md`, change log 2026-12-15): about
  20–85 ms and 52 ms of CPU. Check under Check by hand. The rest of the same check is `done` 2026-12-16 (`launcher.md`,
  change log 2026-12-16; `indexer.md` for GlazeIndex): fewer allocations on one-letter searches (6.2 → 4.1 MB in the
  harness, gen1/gen2 collections during them almost gone); `Search.CombineDuplicates` in one pass, `Destinations.Page`
  only when the search combines; `UsageStore.ForQuery` through an index by the pairs' start, only the pin with learning
  off, at most 5,000 pairs; GlazeIndex A/B (M; not the 12-12 change: per-call searcher setup, lowercasing every name and
  walking the path per entry, now 1.4–4× faster with identical results); the memory figure measured with `dotnet-gcdump`
  (10–22 MB live objects, the rest the GC's committed budget and native WPF and caches; nothing cut); `ranking.db`
  checkpointed after pruning, on quit and on close; the Ctrl+K action list updated in place too.
  - **Rows built only for shown candidates** · `idea` · M. A one-letter search still builds a `ResultItem` (with its
    closures) for each of thousands of matches though a section shows a few. Ranking reads each candidate's title, id,
    subtitle start and build-folder mark, so it'd need a light candidate per provider first and the row afterwards.
  - **`ProjectTests.The_store_keeps_to_its_limits…` fails now and then** · `bug` · S.   Seen in a full parallel run on
      2026-12-16 (an `Add` returned null), never alone (3 of 3 passed); likely the project store's file under load.

- **Slow opens** · `investigating` (2026-12-15) · M. Alt+Space took 300–900 ms a dozen times in a week and 2.2 s once;
  the signal gate, the front-window read and the warm-up are done (`launcher.md`, change log 2026-12-15), but the cause
  of those slow opens isn't known: a busy or hung front app didn't reproduce it. Read the `slow show:` lines: a step with
  low UI-thread CPU waited (disk, paging, the security software), high CPU means work to cut. Ideas (each `idea`):
  `ConcurrentGarbageCollection` back on if `full GC` shows on slow opens; warm-up also when GlazeWM reports the user
  back after a long idle without a lock; the foreground hand-off on a background thread if `foreground` is ever the slow
  step (an AttachThreadInput to a hung app measured 44 ms, so not done); GlazeWM's own late, bunched delivery of key
  presses (six within 44 ms) is upstream.
- **The PC's time zone in the logs** · `idea` · S. On 2026-12-15 the work PC's local time moved from UTC+2 to UTC while
  the launcher ran; `launcher.log` times jumped back two hours at the restart, which breaks log analysis by time. Log
  UTC with an offset, or note it in the log on start.

- **Roadmap bug fixes R1–R7** · `done` 2026-12-12 · M. The reproduced bugs from the launcher audit (specs on the
  `codex/launcher-design` branch, `docs/roadmap/r1`…`r7`): hint row kept Enter, stale file rows, file sort ignored, the
  app window cycle skipped the third window, a page alias lost with the extension connected, failed actions counted, the
  other strong match buried while typing (`launcher.md`, change log 2026-12-12). Checks under Check by hand. Left from the
  briefs (each `idea`, S): stable action IDs and no paths, URLs or titles in the action log lines (R6); check at Enter
  that the cycled window still exists (R4); a per-request token in file search beyond the open generation (R2); private
  sessions kept apart for page aliases (R5); R7 for the extension's own tab rows and Explorer tabs, and a narrow launcher.

- **Ctrl+↵ in the Ctrl+K list ran the highlighted row** · `done` 2026-12-09 · S. On a window's list, Ctrl+↵ (shown on
  Bring to this workspace) focused the window instead. Enter chords in the list now run their action (`launcher.md`,
  Result actions). Check by hand: Ctrl+↵ and Ctrl+Shift+↵ in a window's Ctrl+K list, and a Ctrl+click on a row.

- **Workspaces didn't follow the monitors with a config without anchors** · `done` 2026-12-08 · S. A hand-made GlazeWM
  config (a `bind_to_monitor: <number>` per workspace, no `&groupN_monitor` anchors) logged "no single '&group1_monitor'
  anchor" on every monitor change and never rebound. The launcher now sets each workspace's number (`launcher.md`,
  Workspace manager). Check by hand: undock and dock.

- **Accessibility follow-ups** (2026-12-08 review; each `idea`, they change the look or a default):
  - **Contrast** · S. `FaintBrush` / `--text-faint` #6b7f95 is 4.3:1 on the faces (the launcher placeholder, Zebar graph
    scales) and 2.9:1 on the selected row (an action's detail); about #7d91a7 passes AA in both. Control borders
    (#3a5672, Zebar `--control-line`) are under 3:1; `DangerBrush` is 4.3:1 on the selected row (armed confirm).
  - **Windows contrast themes** · M. Both apps hard-code the palette; follow `SystemParameters.HighContrast` /
    `forced-colors` with system colours.
  - **Text size** · S–M. WPF ignores Windows' "Make text bigger"; a launcher "Text size" setting (a scale on the content)
    and slightly larger 10.5 px keycaps and section labels.
  - **GlazeWM key clashes** · see [keyboard profiles](#glazewm). Confirmations for Alt+Shift+Q / E remain open.
  - **Installer wording** · S. A plain-language pass over the remaining errors (exit codes, `-ReplaceGlazeConfig`,
    registry names, "local bundle"), each saying what to do next.
  - **Zebar** · S each: a text summary for the popup graphs (avg and peak), Storage's header callout (`role="status"`)
    re-reads its busy % each second, a tooltip on the bar's metric strip when it overflows (wheel scrolls it).
- **Shells in background Terminal tabs** · `idea` · M. A Terminal window counts only for the shell in its active tab, and
  only when the title names it. The other tabs (UI Automation on the tab strip) or a prompt that sets its own title
  (the folder) aren't seen; neither are other terminals (WezTerm, Alacritty).
- **Tray apps hidden before the launcher started** · `idea` · S–M. The fix for "minimized apps missing" (2026-12-07)
  only knows windows it saw GlazeWM manage before their app hid them. Finding the others means guessing a process's main
  window among its hidden ones; on the work PC every tray app (Greenshot, OneDrive, CopyQ, PowerToys, Citrix) keeps
  several hidden, titled, captioned message windows, so a style filter isn't enough. Possible signals: the window's
  taskbar/Alt+Tab eligibility when last shown, or persisting the remembered handles across launcher restarts.
- **Show hidden windows (manual)** · `idea` · S–M. A command that finds shell-cloaked, unmanaged windows on the current
  desktop without the remembered handles (for when the launcher wasn't running when GlazeWM died). Needs a filter for
  windows Windows cloaks on purpose (suspended UWP frames, input panels). On the work PC (2026-12-07) the only such
  windows were SystemSettings and TextInputHost `CoreWindow`s and an `ApplicationFrameWindow`, which is also what a
  Store app GlazeWM left cloaked looks like, so the filter is the hard part. Separate from tray apps (hidden, not cloaked).
- **Left from the 2026-12-02 code review** (each `idea`):
  - **`--ensure` fast path** · `done 2026-12-15`. Alt+Space runs `GlazeSupervisor.exe --ensure` (about 50 ms) instead of
    a whole launcher start per press (`launcher.md`, Opening it through GlazeWM).
  - **Pipe debug commands only on request** · S. `debug:crash`, `debug:hang`, `debug:throw`, `debug:rescue:` work in
    every build; gate them behind an environment variable or a setting (the agents' tests would set it).
  - **Per-session pipe name** · S. `GlazeLauncher` is machine-wide; a second signed-in user's launcher can't serve it
    (now logged once and retried with back-off). Needs the supervisor's client changed too.
  - **One shared History copy** · M. Site icons and favorites each copy a profile's `History` (tab URLs share the
    favorites' copy since 2026-12-07); copies are also taken
    file by file while the browser writes (an unreadable copy is caught; a consistent-but-stale one isn't).
  - **No static `Shared` instances** · M. `OpenWith.Shared`, `ExplorerFolders.Shared`, `WorkspaceGroups.LeftToRight`,
    `IndexStarter` as instances passed in, so tests could run in parallel.
- **Change logs out of the area docs** · `idea` · M (2026-12-07 review). `launcher.md` (about 220 KB after the 2026-12-07
  trim), `zebar.md` and `plugins.md` are still mostly change log; moving the logs to `docs/history/` by month would leave
  the current state easy to find.
- **Left from the 2026-12-07 polish review** (each `ready`; the rest of it is done, see launcher.md's change log):
  - **Remove the `clipboard.dat` import** · S. `ClipboardLegacyImport.cs` (DPAPI) reads the text-only history once and
    deletes it. Remove it, its `Dpapi` P/Invoke and its test once home and work PCs have run a build with the SQLite
    history (the work PC has; confirm home: no `%LOCALAPPDATA%\GlazeLauncher\clipboard.dat` there). Keep the one-line
    `RetiredKeys` strip.
  - **Action execution apart from the action list** · M. `MainWindow.Actions.cs` mixes the list UI with running an
    action (`Execute`, `ExecuteWaiting`, the row errors); a small `ActionRunner` would make the running testable.
  - **Named start-up steps in `App.Composition`** · S. `Compose()` is one long method; name its blocks as
    `StartHotkeys` / `StartFocusBorder` already are.
  - **Calculator in parts** · M. `Calculator.cs` (about 850 lines) as tokenizer and parser, evaluator, and units and
    formatting.
  - **Shorter tables in launcher.md** · M. The How it works and Tests tables still have cells of 1–2 KB; one line per
    file, with the details in subsections, would make them readable.

## GlazeWM

- **Keyboard profiles in setup** · `ready` · next release, 2026-12-19. Offer the current layout and a
  Windows-friendly layout that preserves Alt+←/→/↑ and Alt+D/F/V (Alt+Enter is unbound by default since 2026-12-20).
  Check AltGr+R on international
  keyboards. Keep existing bindings on upgrade and verify that Help lists the selected profile's keys.
- **Dwindle-style automatic splits** · `idea` · M · 2026-12-05. Start with one opt-in workspace. Reuse GlazeLauncher's
  event connection to prepare the next split from the focused tile's aspect ratio. Check rapid opens, same-axis splits,
  `Alt+V`, moves, and monitor changes before expanding the trial. See [Tiling behavior](glazewm.md#tiling-behavior)
  for engine limits and other layouts.

## Portability: other screens and a new PC

The setup should work on other screen sizes, resolutions and scaling, and be installable on a new PC without hand edits.

What already adapts:
- Zebar sizes are logical pixels, so they scale with Windows' display scaling. The default 38px
  bar is 38 physical pixels tall at 100% and 57 at 150%.
- Popups are clamped to the monitor they open on (`openActivityPanel` in `src/activity-panel.ts` divides by the scale factor).
- GlazeWM gaps scale with DPI (`scale_with_dpi: true`). The 54px top gap gives the default 38px bar a 16px margin.
- The launcher's workspace manager finds the monitors at runtime (up to six), rewrites the monitor anchors itself, and
  merges a missing monitor's workspaces onto the primary and back (`launcher.md`, Workspace manager).
- The launcher fits the monitor it opens on (`LauncherFit.cs`), and the bar keeps a layout per screen setup.

Items:
- **The offline installer** is built: it sets up a new PC from one folder and updates, reconfigures and removes the
  installation ([`installer/README.md`](../installer/README.md), with its design notes). Its open checks are under
  Check by hand › Installer and GlazeWM; follow-ups are under Installer below.
- **Monitors: open questions** · `idea` · S. How GlazeWM itself places existing workspaces on `monitor_added` before the
  workspace manager acts; whether the config must declare every group's workspaces up front; whether a monitor should
  keep its group by `hardwareId` across docking.

## Installer

- **Browser eligibility and updates** · `bug` · 2026-12-19. The planner predicts silent installation on
  MDM alone and on Entra-only Edge. Account for browser-specific rules, existing central policy and
  unknowns. Confirm actual installation and native host connectivity. Test the update source separately
  with two versions. See the [office checklist](audits/standalone-installer/office-browser-check.md).
- **[Standalone installer audit](audits/standalone-installer/README.md)** · 2026-12-19.
  - `verify` · [F1–F3](audits/standalone-installer/findings.md). Live settings, targeted edits, UTF-8,
    clipboard consent and read-only structured planning implemented. Check migrated non-English profiles.
  - `verify` · [F4–F6](audits/standalone-installer/findings.md). Removal, subsequent update planning
    and reinstall passed on offline 1809. Managed gap returned from 54 to 20 and back to 54 px.
    Widget bundles include the picker manifest. Verify a real 1.0.5 upgrade and custom YAML.
  - `verify` · [F7–F9](audits/standalone-installer/findings.md). Lock, journal, ownership checks, partial
    results and disabled-feature diagnostics implemented. Both diagnostics passed for all four
    bar/index combinations. A brief launcher lock triggered rollback during an immediate retry.
    Added bounded retries and repeated the missing-editor test successfully. Test interrupted swaps,
    long-lived locks, denied UAC, legacy ownership and individual failed post-install tasks.
  - `verify` · [Release checklist](audits/standalone-installer/release.md). Build from clean revisions
    and run the full matrix on licensed offline guests, including actual browser and editor integrations.
- **[Visual installation wizard](audits/standalone-installer/wizard.md)** · `verify` · 2026-12-19.
  `GUI Installer.exe` launches the WPF wizard with examples, presets, undo and separate consents. Clean VM install
  passed. Check standard-user elevation, display scaling, keyboard navigation and real upgrade cases.
  Keep the Windows-friendly keyboard profile for the next release.
  - `verify` · 2026-12-20. Test 5 uses GUI Installer.exe and CLI Installer.cmd. It asks users to
    close windows, explains checklist warnings on hover, and waits until after browser setup
    to ask about sign-in and immediate tiling. Two fresh offline VM runs passed with opposite
    startup choices. Verify upgrades and standard-user UAC on licensed PCs.
    Keep both clean baselines and discard completed test runs.
  - `done` · 2026-12-20. Jump between visited setup steps, keep choices, show checklist status
    icons and offer guides with verified paths after installation and from maintenance.
    Test 4 on the offline browser VM opened both maintenance guides against the installed
    manifest without changing the installation record.
  - `verify` · 2026-12-20. Certificate approval now pauses setup only for a repairable trust
    failure. Exercise the consent screen and UAC on a clean offline image missing certificates.
  - `done` · 2026-12-20. Added checklist icons, an explicit Windows sign-in question, display-based
    Zebar defaults and browser-only completion guidance. Automated tests cover mixed browser modes.
  - `verify` · 2026-12-20. GlazeIndex started before its pipe was ready on the offline VM.
    Wait for status before enabling the drive. Preserve failed-install backups on retry and
    check that unrelated files still require adoption. The failed-session retry passed with
    the drive enabled and no adoption prompt. Fresh install also passed on 17763.107 with
    sign-in startup off. Repeat on slow licensed machines.
  - `verify` · 2026-12-20. Added offline Chrome and Edge illustrations with optional animation,
    copy buttons and a post-install Extensions stage. Check readability at high DPI and the
    full extension setup flow on approved office profiles. Include the guides in the next release.
- **Widget updates and the window picker** · `verify` · 2026-12-19. Required widget pages and local
  permissions are checked. Test upgrading from the 1.0.5 manifest and opening the picker from a workspace.

Follow-ups from the 2026-12-07 review (each `idea`):
- **A machine-wide browser host for one user's files** · S. When a policy allows only machine-wide native messaging hosts,
  setup (as administrator) registers the host under HKLM, but the manifest and host copy are this user's
  (`%LOCALAPPDATA%`), so other accounts on the PC get a host they can't use. Put them under `%ProgramData%` then, or
  say in the plan that it serves only this user.
- **One approval for the prerequisites** · M. A fresh PC asks for administrator approval up to four times (VC++,
  WebView2, GlazeWM, Zebar); one elevated helper could run all four.
- **The app functions in a module** · M. `Install.ps1` still holds the vendor, start/stop and browser-context functions
  that use its paths; with a context object they could move to a module and get tests.
- **Windows 11 test media** · S. The VM checks have only the 1809 ISO.
- **The installation check in every bundle** · S (2026-12-08). `diagnostics\` (with `Check-GlazeInstall.cmd`) comes only
  with full bundles; a component update is checked with the full bundle's copy and `-BundleDirectory`.
- **Offer the smoke check at the end of setup** · `idea` · S (2026-12-08). `diagnostics\Smoke-Check.cmd` ships in full
  bundles but setup doesn't run it, so setup's questions and behaviour stay as they were. A last question (default no)
  could run it once the apps are up; it opens the launcher and a test window, so not during an unattended install.
- **Smoke check follow-ups** · `idea` · S (2026-12-08). Not covered yet and scriptable: the supervisor restarting a
  crashed launcher (`debug:crash`; under the supervisor it's back within seconds, and since 2026-12-16 `launcher.log`
  says `restarted by the supervisor`), a clipboard copy recorded (needs a restore of the
  clipboard and the history entry's removal), present mode's overlay (`present:on` / `present:key:` / `present:off`), and
  the tray icon over UI Automation of the notification area.

## Zebar: theme and layout

- **Bar improvements** · `idea` · 2026-12-19. Follow up after the current installer work.
  - **High priority.** Keep the active workspace and important controls visible on narrow screens.
    Check popup placement on secondary monitors at different scales and picker focus on minimized
    and floating windows. Use the existing [hands-on checks](#check-by-hand) for these cases.
  - **Medium priority.** Make stale collector data recognizable and show recovery. Use distinct shapes
    and hints to reveal available actions, including the workspace right-click and process window picker.
    Measure idle CPU and memory with popups closed. Check screen profiles after docking and battery
    readings after sleep, resume and plugging in.
  - **Bar spacing.** Explore keeping the GlazeWM top gap in sync with bar height while preserving
    custom margins. Today only initial setup computes the gap from the chosen height.
- [A9 Process picker](audits/8b42967/fixes.md#a9-process-picker) · deployed at home 2026-12-19. Simulated
  unavailable, ended, wrong handle and verified outcomes pass. Check retry in the live picker during an outage.
- **Bar workflows W9–W11** (roadmap, `codex/launcher-design`) · `done 2026-12-12`, see Check by hand › Bar workflows ·
  M. The shown workspace stays in view on a narrow bar; a right-click on a workspace or Show windows on a process row
  opens the window picker (`zebar.md`, Window picker). Follow-ups, each `idea`:
  - **Launcher Help for the bar's window picker** · `done 2026-12-12` (`bar.workspace`, `bar.process` in
    `FeatureCatalog.cs`; launcher.md's change log).
  - **Open the picker's list in the launcher** · M. The spec's launcher route (`GlazeLauncher.exe --windows-on N`, a
    "Windows on 12 ×" filter chip with Back and Help) would give window previews and Ctrl+K actions. Needs launcher work.
  - **Back to the popup it came from** · S. From a process row, Esc could reopen the CPU / RAM / … popup.
  - **Smoke check** · S. `Smoke-Check.ps1` could ask `/process/windows` without arguments (400) and for its own PID.
- **Rename a screen profile** · `idea` · S. Profiles are named from their screens ("3 screens: 1920×1080 ×3"); a
  custom name such as "Office dock" was left out to keep it minimal.
- **Tell docks with identical monitors apart** · `idea` · S. The key ignores monitor hardware, so two docks with the
  same resolutions share a profile. Adding the monitors' hardware IDs to the key would separate them.

## Zebar: storage

- **Disk-only and network-only process lists** · `idea` · L. The Top I/O Processes card (built 2026-12-05, see
  `zebar.md`) uses Task Manager's all-I/O counters, which mix disk, network, pipe and device traffic. A true split
  needs a real-time ETW session (kernel disk events; `Microsoft-Windows-Kernel-Network`), which needs admin rights or
  the Performance Log Users group, a stream of events, and gives `System` the cached writes. Test whether an unelevated
  collector can start one before designing it. The user found the I/O list enough for now.
- **Space map, TreeSize-style** · `ready` · M. The backend is done in GlazeIndex ([`indexer.md`](indexer.md), Requests):
  `children` (a folder's items with size and file count, biggest first), `largest`, `types`, `stat`, all in about
  15 ms. What's left is the Zebar view: the collector asks the pipe and passes it to the storage popup; no scan, no
  "Analyze" step. Decisions kept from the earlier design: **leave external USB drives alone** (the user's decision:
  they're touchy as it is; GlazeIndex only indexes internal drives), and measure before adding complexity.

## Zebar: network

- **Network adapter options and cumulative totals** · `idea`. Consider a separate virtual/VPN
  breakdown and decide whether traffic totals should survive collector restarts.

## Zebar: settings

- **More settings** · `idea` · S each: temperature unit, CPU card style (heatmap or sparkline), number of process rows.

## Zebar: left from the code reviews (2026-12-02, 2026-12-07)

Each `idea` (see `zebar.md` and `zebar-collector.md`, Known issues):
- **Visual checks in the repository** · S. The 2026-12-07 polish was checked with a headless harness kept outside the
  repo: the real pages built with stubbed Zebar, GlazeWM and Tauri and a fake collector, screenshots of 24 cases in
  headless Edge (each in an iframe of the exact popup size, because headless Edge has a minimum window width) and a
  normalised DOM dump, compared before and after. Adding it under `zebar-cpu/scripts/` would make CSS work safe to
  check for anyone.
- **Per-tick work in long windows** · S. With 15 minutes of history the bar maps the whole window each second for the
  RAM and GPU sparklines and the network scale, and the CPU popup builds one history per logical processor; keep a
  running peak and per-processor arrays only if profiling shows a cost (goes with Ring buffers below).
- **Popups size themselves** · M. Storage and Network heights are computed from constants that must match the CSS
  (`TILE_LIST_CHROME` in `activity-panel.ts`); measuring after the first render would remove them.
- **Lazy process sampling** · S–M. Most of the collector's CPU; sampling only while a process list is open would save
  it, at the cost of Avg and Peak covering only the time since the popup first opened. The user chose to keep it.
- **Ring buffers for history** · M. The feed copies up to 900 samples per second and memos scan the window; only
  worth it if profiling shows a cost.
- **Socket write timeouts** · S. tiny_http doesn't expose the socket; a webview that stops reading a large response
  could stall the sampling thread (not seen).
- **Local trust token** · S. The Origin and Host checks stop browsers, not local programs (security; deferred).
