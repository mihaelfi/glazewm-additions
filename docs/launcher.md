# GlazeLauncher: workspace-aware app launcher

Read this when you work on the launcher (`launcher/`) or its supervisor (`supervisor/`). Ideas and bugs are in
[`backlog.md`](backlog.md#launcher). New "do something with this result" features are result actions (see Result actions).

A resident WPF (.NET 10) app in `launcher\` in this repository, installed to `%USERPROFILE%\.glzr\launcher\`,
data in `%LOCALAPPDATA%\GlazeLauncher\`. It replaces PowerToys Run on Alt+Space
(PowerToys Run is turned off; Command Palette stays on Win+Alt+Space) and knows about GlazeWM's monitors,
workspaces and windows. Same performance rule as the bar: it stays resident with its window pre-created,
gets pushed updates from GlazeWM instead of polling, and does shell work on one background STA thread.

## Using it

The home PC runs the office release under the updated GlazeSupervisor. Its Alt+Space binding signals GlazeLauncher from
GlazeWM, and the VS Code extension is installed at version 0.1.1.

- **Notification-area icon** opens Settings on click. The context menu opens the launcher, Settings, or Keyboard
  shortcuts, turns Present mode on or off, or quits GlazeLauncher.
- **Present mode** (for demos; off at every start, on for the current run only): each recognised key you press shows in
  large type on the screen you're on. It shows keycaps, the command's other keys, its description, where it comes from,
  and what it did when that can be known: `GLAZEWM [Alt][L] also [Alt][→] Focus window right → Firefox`. The tray menu's
  "Present mode" (checked while on) and Settings › Present mode turn it on and off. While it's on, a small
  "● PRESENTING" chip sits at the top right of that screen, under the bar.
  - **Lines:** at most four by default (`presentMode.maxLines`). The newest line is at the bottom; older ones roll up
    and dim like film credits. The same key again counts up its line (×2, ×3…), with a short pulse; holding a key down
    counts once. After 3 s without a key (`idleSeconds`, up to 60) the lines fade away, or never with "Keep the lines
    until the next key" (`keepUntilNextKey`; newer keys still roll the oldest out). They show at the bottom centre by
    default, or at the top centre under the bar (`position`).
  - **Display** (`display`): the screen you're working on (the default), the primary display, or one display you pick in
    Settings › Present mode, for meetings where you share a single screen. The badge goes there too, and then only clicks
    on that display get a ring. A picked display that isn't connected falls back to following focus (the page says so)
    until it's back. Displays are matched by their device path, so the same monitor on another port has to be picked again.
  - **Which keys show:** GlazeWM's keybindings from its real config (re-read when it changes) while GlazeWM runs. While
    a binding mode is on (`resize`), only that mode's keys show, with a `RESIZE MODE` tag, as in GlazeWM. Then come the
    launcher's own keys (its hotkeys, Alt+0–9, Alt+Shift+0–9, Ctrl+Alt+R), then the keys inside the launcher while it's
    open (Enter, Esc, ↑↓, Tab, PgUp/PgDn, Ctrl chords; not Bksp, ← or →), then common Windows shortcuts (Ctrl+C, Alt+Tab,
    Win+E, Win+Shift+S…; `windowsShortcuts`).
  - **Never shown, kept or logged:** typing (letters, digits and punctuation without Ctrl, Alt or Win), keys none of
    these lists know, and synthetic keys from other programs (AutoHotkey, remote tools, the launcher's own paste).
  - **Outcome** (`outcome`), best effort within 0.5 s of the key, never delaying its line: `→ workspace 13`,
    `→ Firefox` (the app's name, never its window title), `→ Firefox → workspace 12`. After Enter in the launcher, the
    result's name only for apps, windows (the app), commands, keys and workspaces. Never clipboard text, files, folders,
    tabs, favorites or plugin rows.
  - **Click ripple** (`clickRipple`): a short ring where you click: blue for the left button, amber for the right, grey
    for the middle.
  - **Limits:** keys typed into a program running as administrator don't show (UIPI). Sharing a single window in a
    meeting doesn't show the overlay; share the screen. It uses Windows' low-level keyboard and mouse hooks, only while
    it's on.
- **Alt+Space** toggles it (the `hotkey` setting; Settings › General changes it). It opens centred on the monitor GlazeWM has focused, a fifth of the way down. Esc, or clicking elsewhere, closes it.
  It fits that monitor's work area (`LauncherFit.cs`): `windowWidth` is the most it gets, and on a small screen it takes
  at most half the work area's width (not under 560 DIP while there's room) and 65 % of its height, the list scrolling
  instead. A 1080p screen at 100 % keeps 720 DIP and the full nine rows; a 1920×1200 laptop at 150 % gets 640×520 DIP.
  When the monitors change while it's open, it fits itself again once they settle (1.2 s).
  The content fades and slides into place over 125 ms. Typing, navigation, closing and opening a result respond immediately.
- **Tray icon:** while the launcher runs it has an icon in the notification area (a steel tile with a lens; the tooltip
  names the hotkey), so you can see it's running and reach it without knowing the hotkey. A left click (or Enter on the
  focused icon) opens **Settings**. A right click opens a menu: Open launcher, Settings… (the default), Keyboard
  shortcuts (the Keys cheat sheet), Present mode (checked while on; the tooltip then ends with "· presenting") and Quit
  GlazeLauncher. Quit stops the supervisor too (exit code 0), so the workspace
  keys stop until GlazeWM starts it again. Windows 11 puts a new icon in the overflow (^) at first; drag it onto the
  taskbar to keep it in view.
- **Focus border:** the launcher draws the focused window's border itself, the same on Windows 10 and 11: a ring in
  GlazeWM's border colour, 3 px at 100 % scaling, with smooth rounded corners (8 px, like Windows 11's windows), in the gap
  around the window GlazeWM focuses. GlazeWM's own borders use a Windows 11 API (nothing shows on Windows 10), so its config
  turns them off (`window_effects`, see glazewm.md). The ring follows moves, resizes, closing and workspace switches at
  once, and stays away from maximized and fullscreen windows (they have no gap). On by default; Settings › General, "Focus
  border", turns it on or off and sets its thickness, corner radius (0 = square) and colour. While the launcher isn't
  running there is no border.
- **Opening it through GlazeWM** (optional, from the older launcher): GlazeWM can own the launcher key without starting
  a process per press. A keybinding turns a GlazeWM binding mode on and straight off again; the launcher, already
  subscribed to GlazeWM's events, sees the mode turn on and toggles at once. The mode's name is the `glazeSignalMode`
  setting (`glazelauncher-open` by default; empty turns it off). The GlazeWM side (not part of this repo's config;
  add it yourself if you want it):

  ```yaml
  binding_modes:
    - name: 'glazelauncher-open'
      keybindings:
        - commands: ['wm-disable-binding-mode --name glazelauncher-open']
          bindings: ['escape']

  keybindings:
    - commands:
        - 'wm-enable-binding-mode --name glazelauncher-open'
        - 'wm-disable-binding-mode --name glazelauncher-open'
        - 'shell-exec %USERPROFILE%/.glzr/launcher/GlazeLauncher.exe --ensure'
      bindings: ['alt+space']
  ```

  - **Launcher running:** the signal toggles it within milliseconds. The `--ensure` process started alongside sees the
    running launcher and exits without sending anything (a "toggle" would close it again).
  - **Launcher not running:** `--ensure` starts it and opens it (about a second), like `--show`.
  - **GlazeWM paused or not running:** GlazeWM doesn't take the key, so the launcher's own hotkey handles it.

  The mode is turned off by the same key press, so GlazeWM's other keys keep working (while a mode is active, GlazeWM
  only honours that mode's keys; the `escape` binding is a way out if it ever stays on).
- **The keyboard switches to English while it's open** (`switchToEnglish`, on by default; from the older launcher), so a
  search typed in Hebrew or another layout still comes out in English letters. The previous language comes back when it
  closes, also when you click elsewhere. If you change the language yourself while it's open, it's left as you set it.
  In Windows' per-window language mode only the launcher's window switches, so there's nothing to restore. Without an
  English layout installed nothing changes (one log line).
- **The look ("Refined Steel", the bar's tokens):** dark steel surfaces (`#0a111b` / `#0f1926` / `#132134`), 1 px
  edges, the steel accent `#69bbe9`, and chamfered (cut-corner) frames like the bar's: the window itself (cut 6 px, with
  accent notches on its edge), the search box, the selected row, workspace chips (`ws 31`; a window on the current
  workspace gets the highlighted chip), scope chips and keycaps. Section headers are small uppercase labels with a rule
  and their prefix as a keycap at the right (`< for all`). The footer and the action list's shortcuts are keycaps.
  Matched characters are bold in the accent's bright tone, without a box behind them.
- **The selected row** has a steel fill and a 3 px accent bar at its left. When ↑ ↓ (or Tab, Page Up/Down) moves the
  selection, the bar springs up from its centre (180 ms with a small overshoot) while the fill fades in (90 ms); the
  previous row's fill fades out (120 ms) and its bar collapses (80 ms). Typing re-selects without motion. The motion
  respects Windows' animation setting. At its right the row says what Enter does there (`↵ Open on ws 21`,
  `↵ Switch to ws 31`, `↵ Focus`, `↵ Move to ws 13` with `@3`); the space for it is reserved on every row, so selecting
  a row doesn't re-trim its title.
- **↑ ↓ and Tab / Shift+Tab wrap around** in the results and the action list: ↑ on the top row goes to the last, ↓ on
  the last goes to the top. Page Up / Page Down move 8 rows and stop at the ends.
- **Ctrl+J and Ctrl+N move down, Ctrl+P up** (from the older launcher; `navigation.emacsKeys`, on by default), wrapping
  like ↓ ↑, in the results, folder browsing and the Ctrl+K list (its submenus and text-entry levels too). Ctrl alone:
  Ctrl+Shift+N and the like do nothing new. Ctrl+K still opens the actions. No action and no other key used these chords.
- An **empty query** lists recent items for the current workspace ("Recent"; browser favorites too with `home.favorites`), then up to four files and folders you
  opened anywhere ("Recently opened": Windows' own Recent items, `%APPDATA%\Microsoft\Windows\Recent`, with when you opened
  them), then every open window (other workspaces first, "Open windows") as a window switcher. The Files scope (`?`) with
  an empty query lists all of the recent ones (up to 40). GlazeIndex's `recent` request isn't used for this: the files that
  change most are app data (Steam manifests, torrent state, saves, build output), not what you opened.
- **Sections:** with text in the All scope, the best match comes first under "Top hit", then a section per kind, by
  default in this order: Windows (5 rows), Apps (4), Shortcuts (4), Browser tabs (3), Favorites (3), Explorer tabs (3), Commands (3), Settings (3), Files and folders (5), Keys (0 by default: keys show only through `!`), Clipboard (0 by default), then the plugin searches. The order is a setting
  (Settings › Search › Order in All, `search.sectionOrder`); it moves only the sections, not the top hit. A section with more ends in a
  "Show all N …" row ("Show more files and folders" for files, whose total the launcher doesn't know); Enter or → on it
  switches to that scope. Each header names its prefix at the right (`? for all`). ↑ ↓ skip the headers. The sizes, which
  providers search at all, and the home screen's sizes are settings (Settings › Search and General). Each section is
  ranked on its own (better tiers first), so loose matches only fill rows a section would otherwise leave empty, and a
  provider with many loose matches never pushes another's strong match off the list; the top hit is the single best.
  Only each section's best few are kept while ranking (not a full sort of every match), which keeps a one-letter query
  with thousands of matches fast.
- **Scopes and prefixes:** a chip strip under the search box: All · Apps `.` · Windows `<` · Tabs `^` · Files `?` · Env `%` ·
  Commands `>` · Settings `$` · Calculator `=` · Keys `!` · Clipboard `"` (PowerToys Run's keywords where they fit, `$` and `=` included; `>` lists commands, as in VS Code; `^` for tabs, which PowerToys
  lacks; `!` for the keyboard-shortcut cheat sheet; `"` for clipboard history, as in "quoted" text; `%` for environment variables, as Win+R writes them). Typing a prefix first in the All scope
  switches to it and the character leaves the box; Ctrl+Tab / Ctrl+Shift+Tab cycle the chips; a click
  on a chip works too; Backspace in an empty box returns to All; opening the launcher starts in All. **When the chips don't
  fit** (plugin chips added), the row scrolls sideways (`ChipScroll.cs`, `MainWindow.Scopes.cs`): the mouse wheel over it
  scrolls it, the selected chip (Ctrl+Tab, a typed prefix, a click, opening in a scope) is always brought into view with a
  little room from the edge, and a fade with `‹` or `›` shows only on a side where chips are hidden (a click on it pages
  that way). No scrollbar, and the row never takes focus. When everything fits, the row is as before. Windows (`<`) covers
  windows, browser tabs and Explorer tabs; Tabs (`^`) covers both kinds of tab and browser favorites; Files (`?`) covers
  files, folders and the shortcut folders' contents. In a scope, everything matching is one ranked list, and an empty query lists all of it (all
  apps, all commands, all windows and tabs; Files lists recent files, the known folders and every shortcut). The Files scope asks the index
  for 60 results instead of 12. In a scope a typed `.` or `?` is literal, so `?.gitignore` searches files for `.gitignore`.
  Reserved for later providers, with PowerToys' meanings: `??` web search, `_`
  Terminal profiles, `{` VS Code workspaces. (`!!`, PowerToys' history, can't be a prefix now: `!` opens Keys.)
- **The window in front (`#`; `FrontWindow.cs`, design agreed with the user 2026-12-07):** the launcher remembers the
  window that was in front when it opened (not the desktop, the taskbars, Start or its own windows). `#` typed first in All
  opens that window's action list directly (the Ctrl+K list, the crumb showing its icon and title; the rest of the text is
  the filter): `#` ↵ opens Move to workspace ›, `#3` ↵ moves it to workspace 13 (the filter searches the submenu),
  `#float`, `#top`, `#close`. Esc (or ← with an empty filter) goes back to All with an empty box. With nothing in front the
  list has one muted row saying so. **Alt+Shift+0–9 with the launcher open** moves that window (and closes the launcher),
  as the key does when the launcher is closed; before, it found the launcher in front and only switched workspace.
  **`@N` alone** shows a second pinned row, "Move notepad to workspace 13", under "Go to workspace 13" (Enter on the box is
  unchanged; ↓ ↵ moves it, Shift+↵ stays), unless the window is already there. **Home row** (`frontWindow.homeRow`, off by
  default): a "This window" row pinned at the top of the home screen (its title, `This window · notepad`, its workspace
  chip, `· 3 selected` for Explorer); Enter opens its actions, Ctrl+1–9 moves it. `frontWindow.enabled` (on) switches the
  first three off; the home footer then drops `# this window`. Its actions are under Result actions.
- **Window preview** (`preview`, on by default): while a row that stands for a window is selected, a live preview of that
  window shows beside the launcher, like Alt+Tab's (a DWM thumbnail, so it's the window's real, current content). Its
  caption is the window's title, then the program and a note. Which window: a **window** result its own (on any
  workspace: GlazeWM hides other workspaces' windows by DWM cloaking, and DWM still has their content; minimized ones
  show their last content); a **browser or Explorer tab** its window, which shows the window's tab in front, so a
  background tab's note says "Background tab: shows the tab in front" — unless the launcher has a **screenshot of that
  tab** (`preview.tabCaptures`, on by default): then the preview shows it as a still picture captioned with the tab's
  title and `Edge · captured 4 min ago` (the window shows for a moment while it loads). A window's front tab is captured
  when the launcher opens and when focus leaves a browser window (`PrintWindow`, on a background thread; never for
  InPrivate or Incognito windows), kept in memory only: up to 40 pictures and 8 MB, each for 2 hours, and only while the
  tab keeps the same title; a picture goes with its tab or window. A **running app** the window Enter focuses
  (`Actions.NextAppWindow`), "1 of 3 windows: the one Enter focuses" when it has several; an **open browser favorite**
  its browser window (the same note unless it's the tab in front); the **window in front** rows (`#`, the home row, the
  `@N` move row); a **plugin item** with a `window` (the window it resolves to, else its `hwnd`). Everything else, an
  app that isn't running, folder browsing and the action list of a non-window row show none; with the action list open
  on a window row the preview stays. It goes **right of the launcher**, else left, else below (`preview.position`),
  top-aligned, 360 DIPs wide at most (`preview.width`) and narrower on a small screen, never off the work area; no
  preview when nothing fits. It follows the selection after it settles: 150 ms for the first one, 60 ms to swap or
  hide, so arrowing quickly doesn't flicker. It never takes focus and clicks go through it.
  A **clipboard entry** (`"`, with `preview.clipboard` on) shows its content in the same frame and place: the caption
  says `Text`, `Formatted text`, `Image 1920×1080` or `3 files` over the row's subtitle; text shows its first 200 lines
  (at most 20,000 characters) with "First 200 of 1,234 lines" under it, in a monospace font when it comes from an editor
  or terminal or looks like code (indented lines, `;` `{` `}` line ends, many brackets); an image shows larger (decoded
  at most 1,440 px wide); files show the first 30 paths and "+ N more"; a rich entry's RTF (up to 512 KB) renders as a
  white page through WPF's own RTF reader, and an entry with only HTML shows its plain text with "Formatted (HTML): shown
  as plain text" (HTML is never rendered: no scripts, nothing loaded from the network). The preview's height follows the
  content. It's loaded off the UI thread only when the row is previewed (the database and the image file), and it
  doesn't scroll (the window is click-through).
  A **plugin item that has a
  picture** (`preview` in [`plugins.md`](plugins.md#previews)), such as a background tab listed by the browser extension,
  shows the window meanwhile and then the plugin's picture of the item itself, captioned with its title, the plugin
  and "captured 3 min ago"; the tab in front keeps the live window. Pictures are kept in memory while the launcher is
  open (at most 24) and dropped when it closes.
- **Browser extension** (Edge and Chrome, in the plugins repository's `browser/`): a plugin that lists **every** open tab
  with its URL (in `^` and the Browser tabs section, like the launcher's own tab rows: its search joins the Tabs scope,
  `scope` in [`plugins.md`](plugins.md#searches)), switches to (Enter) or closes (Ctrl+W) a tab exactly, and gives the
  preview pictures of background tabs. The browser starts `GlazeBrowserHost.exe` (`browser-host/`) as its native
  messaging host, which only relays to the plugin pipe; it runs from a copy in `%LOCALAPPDATA%\GlazeLauncher\browser-host\`
  that the launcher refreshes at start (`BrowserHost.cs`), so a browser never locks the launcher's folder. While the extension of a browser is connected, the built-in Browser
  tabs rows of that browser's process are left out (`supersedes`); other browsers keep them.
- **Loose search (`*`):** a query that starts with `*` (`*base tfs` or `* base tfs`; not `*.zip`, the file extension
  filter) matches its words **in any order and anywhere** in the text ("words in any order" tier, below substring), and
  shows letter-by-letter (subsequence) title matches in All too; subtitles never match letter by letter in All. Words
  may also be split between the title and a subtitle field (`*repos _git`: the tab's title and its URL), ranked as a
  subtitle match. Each All section shows **2 more rows** (a section of size 0 stays out). It works after a scope's
  prefix: `^*base tfs` (the `^` becomes the chip, `*base tfs` stays in the box). The `*` stays in the box as typed.
  **How it shows:** a `loose` chip next to the `ws` chip while the query is loose (tooltip "Any word order, looser
  matching"); the All placeholder says `* any order` (and so do the Apps, Windows, Tabs, Commands, Keys and Clipboard
  placeholders, not Files, where words already match in any order); the home footer shows `* loose`; while two or more
  words are typed without `*`, the footer adds `* any order`; and the Keys list has a `*` row. **Suggestion row:** a
  query of two or more words without `*` that found nothing, or at most 2 results that are all weak (below "words in
  order": no word-start match in the typed order), gets a last row "Try *<query> for a looser search"; Enter, → or a
  click puts `*` before the words (after a leading `@N`) and searches again. It's always the last row, never the top hit,
  and not shown when no provider was searched at all. Files stay strict (whole words in any order, never
  letter by letter; the `*` isn't sent). A plugin's query search gets the text without the `*` and `"loose": true`.
  `*` can't be a plugin's prefix.
- **Windows actions (`search.providers.windowsActions`, on by default; in `>` and All's Commands section, subtitle
  `Windows`):** Lock, Sleep, Hibernate, Shut down, Restart, Sign out, Turn off screen, Empty Recycle Bin. None needs
  administrator rights. They match by name or by other words for them (`shutdown`, `power off`, `turn off`, `reboot`,
  `log off`, `screen off`, `trash`…; a word that matched shows in the subtitle, `Windows · reboot`); in All only real
  word matches count (no loose subsequence), so one never becomes a top hit by accident. Aliases and frecency work as for
  the other commands (usage key `cmd:win:<id>`).
  - **A second Enter:** Shut down, Restart, Sign out, Sleep, Hibernate and Empty Recycle Bin. The first Enter turns the
    result row red and it reads "Press Enter again to shut down"; the footer says `↵ again to confirm   any other key
    cancels`. The second Enter on that row runs it. Any other key (Esc only cancels; the launcher stays open), moving the
    selection, a new query or scope, or the launcher closing cancels. Late results (a provider refreshing) keep the same
    row armed. A mouse click is an Enter (click twice). Shortcuts never run them. Lock and Turn off screen run at once.
  - **Sleep** uses S3 sleep (`SetSuspendState`) where Windows offers it. On a **Modern Standby** PC (S0 low power idle,
    no S3; `SetSuspendState` fails there) it turns the screen off, which is how Windows enters that standby. It's hidden
    when the PC has neither. **Hibernate** shows only while hibernation is on (`IsPwrHibernateAllowed`, checked on each
    open). **Shut down** is like the Start menu's (a hybrid shutdown when Fast Startup is on); shut down, restart and
    sign out ask every app to close (no force), so an app with unsaved work can stop them with Windows' own screen.
    The launcher saves `usage.json` first.
  - **Empty Recycle Bin** shows what's in it (`Windows · 53 items, 375.4 MB`, read on each open) and does nothing when
    it's already empty. Windows doesn't ask again (the second Enter was the confirmation); its progress window stays.
  - **Turn off screen** waits half a second (so the Enter key's release doesn't wake it) and sends `SC_MONITORPOWER` to
    the launcher's own window.
- **Windows Settings pages (the Settings scope, `$`;** `search.providers.settingsPages`, on by default; All's "Settings"
  section, 3 rows, after Commands): about 120 Settings pages (`ms-settings:` URIs: System, Bluetooth & devices, Network,
  Personalization, Apps, Accounts, Time & language, Gaming, Accessibility, the common Privacy pages, Windows Update and
  security) and about 30 classic tools (Control Panel items, MMC consoles: Network Connections, Sound Control Panel, System
  Properties, Advanced system settings, Performance options, **Environment variables** for your account
  (`rundll32 sysdm.cpl,EditEnvironmentVariables`, no admin needed), Device Manager, Programs and Features, Credential
  Manager, Power Options, File Explorer Options, Internet Options, Indexing Options, user certificates, Disk Management…).
  The table is `SettingsPages.All` in `SettingsPages.cs`, one row per page: id, Windows 10 title, later titles by build,
  category (Windows 10's and, when it moved, Windows 11's), target, keywords, min/max build, and for tools their System32
  file, Control Panel canonical name, `Admin` and `InStartMenu`. A row is all it takes to add a page.
  - **Matching:** the usual fuzzy tiers on the title, then on the page's other names (renamed pages: "Apps & features" still
    finds "Installed apps") and its keywords ("wifi" → Wi-Fi, "resolution" → Display, "uninstall" → Installed apps and
    Programs and Features, "dark" → Colors, "path" → Environment variables, "hidden files" → File Explorer Options). A word
    that matched shows, highlighted, in the subtitle (`Settings › System · resolution`); such a match is never in the Exact
    tier and ranks after title matches of its tier, so "bluetooth" puts "Bluetooth & devices" before "Devices". Privacy
    and accessibility pages that share a name (Camera, Speech, Mouse) come after the main one. In All only real word
    matches count (no loose letter-by-letter), the provider adds nothing to the score (an app of the same name ranks
    first), and the tools the Start menu already has (Control Panel, Services, Event Viewer, Task Scheduler, Computer
    Management) show only under `$`, since Apps finds them. Aliases and frecency work as elsewhere (usage key `set:<id>`);
    the home screen shows only recently used pages; an empty `$` lists them all.
  - **Subtitle:** `Settings › <category>` (Windows 10's names on Windows 10: `Update & Security`, `Ease of Access`), or
    `Control Panel` / `Windows Tools` (`Administrative Tools` on 10), plus `· needs administrator`. Glyph by category.
  - **Enter** opens the page (ShellExecute: no inherited handles) and the launcher closes. Disk Management, Local Users and
    Groups, Local Group Policy Editor and Windows Features need an administrator: Enter is "Open as administrator" (UAC;
    a console through `mmc.exe` with its full path; a declined prompt is not an error). Ctrl+K: Run as administrator
    (Ctrl+Shift+Enter, classic tools only), Copy link / Copy command, aliases.
  - **Version-aware** (Windows 10 1809, build 17763, through Windows 11): a page shows when the build is within its
    min/max (e.g. Volume mixer from 1903, Optional updates from 2004, Bluetooth & devices, Cameras, Disks & volumes from
    Windows 11, Dynamic Lighting from 22H2, Hearing devices from 24H2; Tablet mode, Backup and Background apps only before
    Windows 11) **and** the Settings app knows it: the launcher reads the `ms-settings:` names compiled into
    `%WINDIR%\ImmersiveControlPanel\*.dll` once per run, in the background (266 names on build 26300; removed pages such
    as `cortana` and `tabletmode` aren't there). Fewer than 100 names, or no `display`, means the read went wrong, and then
    only the table counts. Titles follow the build (Apps & features → Installed apps on 22H2; Power & sleep → Power &
    battery; Focus assist → Focus). Battery pages show only with a battery; a tool shows only when its file is in
    System32 (Home editions lack `gpedit.msc` and `lusrmgr.msc`); no `ms-settings` handler hides every Settings page.
  - **Policy-aware**, read again on each open: `NoControlPanel` ("Prohibit access to Control Panel and PC settings")
    hides everything and the chip; `SettingsPageVisibility` (`showonly:` / `hide:` page lists, the machine policy before
    the user's) hides Settings pages; `DisallowCpl` / `RestrictCpl` hide classic tools by canonical name (tools without a
    Control Panel item, such as Environment variables, aren't covered by RestrictCpl).
- **Calculator (the Calculator scope, `=`;** `search.providers.calculator`, on by default; `search.sectionSizes.calculator`
  1): `Calculator.cs` is its own small evaluator (recursive descent over the typed text; no `eval`, scripting engine or
  `DataTable.Compute`, no package). The result updates as you type.
  - **What it reads:** `+ - * / ^` (`**` too; `^` groups right to left, `2^3^2` = 512; unary minus is looser than `^`,
    `-2^2` = -4), parentheses, `×` `÷` `−`. `%` between two operands is the remainder (`10 % 3` = 1, also `mod`); after a
    number it's percent: `50%` = 0.5, `200 + 10%` = 220, `200 - 10%` = 180, `15% of 80` = 12 (a minus after `%` makes it a
    percent, so write `10 mod -3`). Implicit multiplication: `2pi`, `3(4+5)`, `(1+2)(3+4)` (same precedence as `*`; two
    numbers side by side are an error, not a product). Numbers: `.` is always the decimal point (whatever the Windows
    culture); `,` groups thousands only in strict groups of three (`1,234,567.5`; `1,23` is an error) and never inside a
    function's arguments, where it separates them (`max(1,234)` = 234; `;` works too); `_` groups anywhere between digits
    (`1_000_000`). Also `1e-3`, `0xFF`, `0b1010`. Functions `sqrt abs round floor ceil min max log ln sin cos tan`
    (`log(x, base)`, `round(x, places)`), constants `pi` (`π`), `e`, and `ans` (the last result you copied or pasted, this
    session). Angles are radians; `°` or `deg` after a number means degrees (`sin(30°)` = 0.5). Byte units, 1024-based as
    Windows shows sizes: `B KB MB GB TB PB` (`KiB`… mean the same); a sum of them shows in the largest unit that fits
    (`512 KiB + 512 KiB` = 1 MB). A conversion at the end: `in hex`, `in bin`, `in dec`, `in MB` (or `to`).
  - **Precision:** `decimal` while it fits (exact: `0.1 + 0.2` = 0.3, `2^64` in full), `double` after an overflow, for tiny
    results and for functions. Results show 15 significant digits (`1/3` = 0.333333333333333); whole numbers show every
    digit up to 28; beyond that `1.26765060022823E+30`. Errors show on an inert row in `=` ("Can't divide by zero",
    "Incomplete expression", "Bad thousands separator", "Unknown name", "Result too big"…), never an exception.
  - **The row:** the result is the title, digits grouped (`1,234,568.5`); the subtitle is the expression as understood
    (`12 × 7`, `2 × π`, `10 mod 3`) and, for a whole number below 2^64, its hex and binary (`0x54 · 0b101_0100`), or the
    bytes for a size. **Enter copies the result** without grouping (`1234568.5`, `1536 MB`, `0xFF`) and the launcher
    closes; **Ctrl+Enter pastes it** into the window that was in front (the clipboard history's paster). Ctrl+K: Copy
    result, Paste into the previous window, Copy expression (as typed), Copy as hex, Copy as binary. None counts towards
    frecency; clipboard history records the copy only while it's on. An empty `=` shows the previous result (`ans`). A
    leading or trailing `=` is ignored (`=12*7` after the chip, `12*7=`), and the footer leaves out the `* any order` hint
    on the calculator's row.
  - **In All**, math typed without `=` gets the same row pinned on top (Enter copies), but only when the text looks like
    math (only expression characters, a digit, and an operator, a parenthesis or a letter), really does arithmetic (an
    operator, a function, `0x`/`0b`, a conversion; not a plain number such as `42`, `1e5` or `10gb`) and works out; errors,
    dates (`2026-12-07`, `7/12/2026`), loose queries and `@N` show nothing. The "Try *…" row isn't offered then. A text
    that starts with another scope's prefix (`.5*2`) picks that scope; type `=.5*2`. `sectionSizes.calculator` 0 keeps it
    to `=` only.
- **Typed paths (in All and Files `?`;** `search.providers.paths`, on by default; `search.sectionSizes.paths` 6, the
  "Paths" section, first in All): typing a path behaves like Win+R. `C:\Win`, `c:/windows/`, `\\server\share\docs`, `~\Docs`
  (`~` is the profile), `.\` and `..\` (from the folder of the Explorer window that was in front, else the profile; `.\`
  typed in All works although `.` is the Apps prefix), and `%VAR%\sub` (in `?`, or in All when the `%` scope is off).
  `TypedPath.cs` works the text out without touching the disk; a variable that's unknown or a secret makes it no path.
  Pasted paths work as they come: in quotes (`"C:\x\"`, `'…'`; a quoted path pasted whole in All isn't taken as the
  clipboard prefix `"`), with doubled backslashes from a JSON or C# string (`C:\\src\\x`; a UNC start `\\\\server` becomes
  `\\server`), with forward slashes, and with a trailing separator (which lists the folder).
  - **Rows:** the path itself when it exists (a folder or a file, with its usual actions), then the items of its folder
    that complete the last name: names that start with the typed part, then names that contain it (folders first, then
    by name; hidden items only when the typed part starts their name: `~\AppD` → AppData). Completions that start with
    the typed part rank in the top tier, so a typed path's rows come first in All. A trailing `\` lists the folder. A
    missing path says "Not found"; while the background answers are on their way, "Looking…".
  - **Nothing waits on a disk or server:** existence comes from `PathExistence` and the folder's items from
    `PathChildren.cs` (GlazeIndex's `children` for indexed local folders; a direct read for the network, removable
    drives or when the index can't list it, a network one on a thread of its own; at most 2000 items, kept 30 s). A server
    or share name (`\\server`, `\\server\share`) is one row that Explorer opens; it's never listed.
  - **→** on a local folder browses it as usual; on a network folder (GlazeIndex doesn't index the network) it puts
    `path\` in the search box, which lists its items. Enter opens (`folders.openIn` applies).
  - **A folder search:** `~ notes` or `%appdata% code` (a variable or `~`, a space, words) searches the file index
    inside that folder (`search` with `in`, 40 results); plain file search leaves such a query alone.
  - **In folder browsing**, a path typed in the filter (`D:\Ga`, `..\other`, `%appdata%\Code`) shows the path rows
    (relative ones from the folder being browsed); → browses there.
- **Environment variables (the Env scope, `%`;** `search.providers.env`, on by default; `search.sectionSizes.env` **0** =
  only after `%`): the user's, the machine's and the sign-in session's variables from the registry plus the launcher's
  own, read again in the background each time the launcher opens (`EnvironmentTable.cs`; the user's value wins, `Path`
  is the machine's then the user's), and well-known folders without a variable: Desktop, Documents, Downloads,
  Pictures, Music, Videos, Startup (yours and all users'), Start menu programs (yours and all users'), SendTo, Recent,
  Fonts, Templates, the GlazeWM config (`~\.glzr\glazewm`), the Zebar config, the launcher's data folder and GlazeIndex's.
  - **Matching** by name: `%user` → USERPROFILE, USERNAME, USERDOMAIN; `%appd` → APPDATA, LOCALAPPDATA; `%prog` →
    ProgramFiles, ProgramData. A closing `%` puts that variable on top (`%appdata%`). Only when no name matches, values
    match too (`%roaming` → APPDATA). An empty `%` lists everything.
  - **Rows:** `%NAME%`, the value, and for a path value whether it exists (`· folder`, `· file`, `· not found`); the badge
    says user, system, session or process. A path value: Enter opens it, → browses it; Ctrl+K: Copy value, Copy `%NAME%`,
    Open shell here › (Ctrl+Enter Terminal), Open file location (a file value gets the file actions). Other values (and
    lists such as PATH): Enter copies the value. Every row: Edit environment variables (Windows' dialog).
  - **Paths in the scope:** `%appdata%\Code` (typed after the chip as `appdata%\Code`) is a typed path, and
    `%appdata% code` a folder search, as above.
  - **Secrets:** a name that contains `TOKEN`, `SECRET`, `PASSW`, `PWD`, `CRED`, `KEY`, `AUTH`, `CERT`, `COOKIE` or
    `SESSION`, or with a part between `_`, `-` or `.` that is `PAT`, `PASS`, `PW`, `SAS` or `CONNSTR` (any case;
    `REGISTRY_PAT` and `GH_TOKEN` yes, `PATH` no; `EnvSecrets`). Its row shows `•••••••• hidden`; the value is never
    matched, never expanded into a path, never logged (the log names actions and the variable only); Copy value needs a
    second Enter and marks the copy private, so neither the launcher's clipboard history nor Windows' keeps it.
- **Clipboard history (the Clipboard scope, `"`;** `search.providers.clipboard`, on by default): text, images and copied
  files, kept on this PC across restarts (`clipboard.db` and `clipboard-images\` in the data folder) up to a size limit
  (1 GB by default). An empty `"` lists pinned entries first, then the newest; typing searches all of it (a word or
  substring anywhere in the text; several words anywhere in the typed order, or with `*` in any order; no loose
  subsequence matches, since long text matches almost anything), newer entries winning a tie. Each text row shows the
  text on one line (line breaks as `⏎`, at most 240 characters; when the match is further in, the text from a little
  before it, starting with `…`) and `Clipboard · 12 lines · 3.4 KB · 5 min ago · Notepad` (lines and size only for
  multi-line or long text; the program that copied it when Windows says). An **image** row shows its thumbnail,
  `Image 1920×1080` and `Clipboard · PNG · 412 KB · 5 min ago · SnippingTool`; images match `image`, `png`, their size
  (`1920x1080` or `1920×1080`), the program and the date (`2026-12-07`). A **files** row shows `report.txt + 2 more` and
  `Clipboard · 3 files · C:\Folder · …`, and matches the paths. A **Pinned** badge marks pinned entries, a **Rich** badge
  text kept with its formatting (`Pinned · Rich` for both). Not on the home
  screen, and not in All unless `search.sectionSizes.clipboard` is above 0 (a "Clipboard" section last).
  - **Enter pastes** into the window that was in front when the launcher opened: the launcher puts the entry on the
    clipboard (the whole text, read from the database if only its start is in memory, with its HTML and RTF for a rich
    entry, so Word or Outlook keep the formatting; an image as a bitmap and as `PNG`;
    files as Explorer's Ctrl+C puts them), closes and gives that window the focus back, waits until it really is in front
    (up to 600 ms), then sends Ctrl+V (`SendInput`; a held Shift or Win is released first). If that window is gone or
    doesn't come back, nothing is typed and the entry is just on the clipboard. **Shift+Enter** only copies it.
    A **Rich** entry also has **Paste as plain text** (**Ctrl+Shift+Enter**; only the Unicode text, without the HTML and
    RTF) and Copy as plain text (Ctrl+K). With `clipboard.pastePlainByDefault` on, Enter (and Shift+Enter's copy) uses
    the plain text and Ctrl+Shift+Enter is **Paste with formatting**. Plain entries are pasted as before.
    **Ctrl+Delete** forgets the entry (the launcher stays open). Ctrl+K also has **Pin** / **Unpin** (a pinned entry is
    never removed by the limits or the clears) and the three clears below. Pasting moves the entry to the top again.
  - **Clear:** "Clear clipboard history: last hour", "…: last day" and "Clear clipboard history" (all) are commands under
    `>` and in an entry's Ctrl+K (↵ twice; `Clipboard · 12 entries from the last hour`; inert when there's nothing to
    clear; aliases work), and buttons on the Settings window's Clipboard page. **Pinned entries stay.**
  - **What's kept:** Unicode text up to 1,000,000 characters; images (the clipboard's `PNG` format, else `CF_DIB`) up to
    64 megapixels, stored as PNG files named by a hash of their pixels; copied files (`CF_HDROP`) as their paths (up to
    10,000). A copy with both text and an image (Excel cells) keeps the text. **Formatting** (`clipboard.richText`, on):
    a text copy's `HTML Format` (CF_HTML) and `Rich Text Format`, up to 8 MB each before compression (a larger one is
    dropped and the text kept), Brotli-compressed and counted in the size limit; HTML that only wraps the text (no
    formatting tags, no `style`, no classes a `<style>` block styles) isn't kept. Search looks at the plain text only.
    Copying the same text again replaces its formatting with the new copy's (none: it's plain now), except a copy the
    launcher makes itself (Paste as plain text), which keeps the entry's formatting. The same content again moves to the top
    instead of repeating (the same picture as PNG or as a bitmap counts as the same). **Never kept:** anything a program
    marks as private, as password managers do (`ExcludeClipboardContentFromMonitorProcessing`,
    `CanIncludeInClipboardHistory` = 0, `Clipboard Viewer Ignore`); copies from the programs in `clipboard.excludedApps`
    (KeePass, KeePassXC, 1Password and Bitwarden by default); whitespace-only text. Nothing is ever recorded in
    `usage.json` for an entry.
  - **Limits:** `clipboard.maxSizeMB` (1024) counts the database plus the image files. Past it, the oldest unpinned
    entries go until the history is under 90 % of it, and the freed space goes back to the disk in steps (incremental
    vacuum, never a blocking full one). `clipboard.keepEntries` and `clipboard.keepDays` are optional extra limits
    (0 = none, the default).
  - **Not plain memory any more, and not encrypted:** the database is readable by this Windows account only (the data
    folder's access list; the database file and the images folder get one explicitly: this user, SYSTEM and
    Administrators). With `clipboard.keepAfterRestart` off, the history is still on disk while the launcher runs, and
    deleted when it quits or starts. Turning the switch off stops listening at once and deletes the database and the
    images. The older DPAPI-encrypted `clipboard.dat` (from `clipboard.persist`) is imported once and deleted.
  - **How:** the launcher's own window is a clipboard format listener (`AddClipboardFormatListener`, `WM_CLIPBOARDUPDATE`):
    no polling, and it doesn't depend on Windows' own history (Win+V), which a user or policy may turn off and which a
    background program can't read reliably. The UI thread only notes the change; a reader thread of its own opens the
    clipboard and copies its bytes (Office renders HTML and RTF only when asked, which can take a while for a big
    selection); hashing, compressing, PNG encoding,
    thumbnails and writes happen on the history's writer thread (see How it works, Clipboard history store).
- **Plugins** (other programs' results; the protocol is [`plugins.md`](plugins.md)): a plugin running inside another app
  (a VS Code extension) connects to the pipe `\\.\pipe\GlazeLauncher.Plugins`; a script or CLI tool is described by a
  manifest in `%LOCALAPPDATA%\GlazeLauncher\plugins\` (`*.json` or `<folder>\plugin.json`, watched) and started on demand
  over stdio. Each plugin declares its searches, result types and actions. Each search gets its own **scope chip** after
  Clipboard (with its prefix, if it has one, e.g. `{` or `#`; Ctrl+Tab cycles through them too) and a **section in All**
  after the launcher's own (3 rows by default; `Show all N in …`). A **push** search's list (open tabs) is matched here like
  any other provider; a **query** search (large data) is asked in the background and its answer shows when it arrives.
  An item whose type extends `path`, `url`, `window` or `text` gets the launcher's own actions for that kind (Open, Open file
  location, Open shell here, Copy path…), after the plugin's own. **Running a plugin's action** waits up to 1.5 s for the
  plugin ("working…" on the row): then the launcher closes (and focuses the item's window through GlazeWM when the action
  says so), or stays open for actions that keep it; a failure shows the plugin's message on the row, red, for 4 s.
  A plugin that disconnects takes its chips and rows with it; a broken or slow one never blocks the launcher. The pipe
  command `plugins` logs every plugin's state. A sample stdio plugin is in [`plugins/projects/`](plugins/projects/).
- **Keyboard shortcuts (the Keys scope, `!`;** from the older launcher's cheat sheet, `search.providers.keys`, on by
  default): every key, searchable. An empty `!` lists, in this order: the launcher's global keys (its hotkey, the Keys
  hotkey when set, Alt+0–9, Alt+Shift+0–9, Ctrl+Alt+R), GlazeWM's `keybindings` and then each binding mode's keys in
  config order (subtitle `GlazeWM · <group>` or `resize mode · <group>`), and last the keys inside the launcher
  (`Launcher · Inside the launcher`: Enter and its variants, Ctrl+K, Ctrl+0–9, Ctrl+W, the selection keys, Ctrl+Tab,
  each scope prefix, browsing keys, Ctrl+,, Esc). Each row shows its key combinations as keycaps at the right (⇧ for
  Shift; combinations that don't fit are left out). Typing searches the title, the keys (`alt+shift+3` or
  `alt shift 3`), the commands (shown and highlighted in the subtitle, `GlazeWM · move --workspace 3; focus --workspace 3`)
  and the group; the title wins a tie.
  - **GlazeWM's keys** come from its `config.yaml` (`GLAZEWM_CONFIG_PATH` when set, else
    `%USERPROFILE%\.glzr\glazewm\config.yaml`), read with YamlDotNet and **never written**. Each binding gets a readable
    title ("Move window to workspace 3 and follow" for `move` + `focus` to the same place), and the comment right above
    it is its group (first sentence), kept for the bindings below it until a blank line. Bindings and modes that drive
    the launcher itself (they name `glazelauncher`, or turn the `glazeSignalMode` mode on or off) are left out: the
    launcher's own hotkey row stands for them. The file's time and size are checked when the launcher opens; it is
    parsed again (in the background, about 50 ms) only when they or `glazeSignalMode` changed. A missing or invalid
    file shows one pinned row in `!` saying why (`GlazeWM's config isn't valid YAML (line 12): …`; Ctrl+K › Copy path),
    and the launcher's keys are still listed.
  - **Enter on a GlazeWM row runs it** (`↵ Run in GlazeWM`): the launcher closes, gives focus back to the window that
    was in front (GlazeWM's commands act on its focused window), and sends each command exactly as the config has it,
    in order, through `GlazeClient` (no quotes added; the first one GlazeWM refuses stops the rest, logged). Ctrl+K:
    Run · Copy keys (`Alt+H, Alt+←`) · Copy command (`move --workspace 3; focus --workspace 3`). Launcher-key rows have
    nothing to run (an inert "Press the keys to use it" and Copy keys; no ↵ in the footer). Ctrl+1–9 do nothing here.
  - **Keyword-only by default** (`search.sectionSizes.keys` = 0): typing in All never shows keys, so ordinary searches
    don't get dozens of keybinding rows. A size above 0 adds a "Keys" section after "Files and folders" (`! for all`),
    still never on the home screen.
  - **Opening it straight away:** the optional Keys hotkey (`cheatSheetHotkey`, none by default; the older launcher
    used Alt+Shift+/) or `GlazeLauncher.exe --keys`, which a GlazeWM keybinding can run: the launcher opens in `!`; when
    open elsewhere it switches to `!`; when already showing the keys it closes.
- Typing searches **apps** (Start menu and Store apps, from `shell:AppsFolder`), **open windows** (by title or process),
  **open Chrome and Edge tabs**, **browser favorites**, **open File Explorer tabs**, **folders**, **shortcut folders**, **commands** (tiling direction, floating, fullscreen, redraw, reload config, pause, workspace Sync, re-index, quit) and **Windows actions** (lock, sleep, shut down…).
  The app index skips packaged entries missing from the current user's installed package inventory, Windows Store stubs, and direct Store product links.
  Matching ranks exact > prefix or whole word > word start > **words in order** > initials (`vsc` → Visual Studio Code) >
  substring > (with `*`) words in any order > subsequence. **Words in order:** with several words, each starts a word of
  the text (after a space, `.`, `-` …, a camelCase capital, or after an acronym: `TFS|Base`), in the typed order, so
  `tfs base` and `tfs repos` find "TFS Contoso.Base - Repos"; every provider shows these in All. Each word is highlighted.
  **Subtitle fields** match too (a tab's or favorite's URL, a favorite's subfolder, an Explorer tab's path, a window's
  process name, a shortcut's target and group, a known folder's path, a plugin item's keywords, a key's command); within a
  tier a **title match comes before a subtitle match**. The case of the text doesn't matter (matched without copying it).
  Within one match tier, a title that starts with the query comes first (`app-notes` finds `app-notes.txt` before
  `my-app-notes.txt`, which matches as whole words too), then a concrete open window on another workspace, then open windows on the current workspace, then app and command results. Provider priority and a bounded frecency boost refine the order within each group.
  **Enter runs the row shown as selected.** Right after the query changes (300 ms, `SelectionHold.cs`), a provider that
  answers late (file search, a plugin) can add rows above but doesn't move the selection off the row you see; later
  refreshes keep a row you moved to, as before.
  The matching characters are highlighted in result titles, including non-adjacent fuzzy matches. When a window only matches by process name, the highlight is in its subtitle. The `@N` workspace token is separate from the text match.
- **Apps:** Enter opens it. If it is already open, Enter focuses its window instead; pressing it again cycles through that app's windows.
  Ctrl+Enter opens a new window. The badge `● 12 21` shows the workspaces where it's open. For an existing window, use
  Ctrl+K and choose **Bring to this workspace** or **Move to workspace**. An app whose only window it hid itself (an app
  that "minimizes to the tray") shows `● hidden` and "running, window hidden"; Enter (**Show window**) shows that window on
  the current workspace and focuses it. This works for windows the launcher saw GlazeWM manage before they were hidden; an
  app hidden before the launcher started still shows **Open**, which for single-instance apps (Signal, Discord, Teams)
  usually brings its window back.
- **Windows:** Enter switches to the window's workspace if hidden and focuses the selected window. A minimized window is
  restored first, to the state it had before (tiling or floating); its badge says `ws 12 · minimized`. Ctrl+Enter brings
  it to the current workspace. A window its app hid (see Apps) is listed too, badge `hidden`, subtitle "hidden by its
  app", no preview; when searching and in `<` on its own, not among the home screen's open windows. Its actions: Show
  window (Enter), Open file location, Close window, End task.
- **Go to a workspace:** a query that is only `@N` shows **Go to workspace N** at the top; Enter switches to it. The same one-digit/two-digit rule as below applies. The usual list stays below it, so ↓ still picks a window or app to send there.
- **Browser tabs:** Search by tab title. A tab result shows the tab glyph, with a small chamfered steel chip on its
  bottom-right corner holding the browser's icon (the "app it lives in" badge, from the older launcher), and the browser
  and workspace in its subtitle and chip. Enter switches to that workspace and selects the existing tab. Chrome and Edge use Windows UI Automation without an extension or a change to browser settings.
  Titles lose the status text Chromium appends (`Docs - Sleeping - Memory usage - 133 MB` → `Docs`). With
  `browserTabs.matchUrls` (on by default) each browser window's address bar is read too, so its **active tab** also
  matches by URL, with or without `https://` (`example.com/rel` finds it, the match highlighted in the subtitle), and its
  subtitle says `Edge tab (active) · example.com/releases`. A title match of the same quality ranks above a URL match.
  Background tabs expose no URL in UI Automation. With `browserTabs.inferUrls` (on by default) the launcher **guesses
  it from History**: the most recently visited page with the tab's exact title, in the window's profile (every profile
  of the browser when that's unknown). The row then says `Edge tab · ≈ docs.example.com/guide` (`≈`: from History),
  with ` ?` after it when 2–3 pages share the title or two open tabs have it; a title 4 or more pages share ("Inbox",
  "Home") and the browser's own pages get no guess, and private windows are never looked up. A guessed URL matches like
  the active tab's (a little lower), names the page for aliases, and gives Copy URL ("guessed from History"). The guesses
  arrive a moment after the launcher opens (the rows update); a tab newer than the History copy (at most a minute old,
  refreshed only when the browser wrote it) has none until the next copy. Without a guess, a background tab matches by
  title only (from the older launcher).
  **Profiles and private windows:** when the browser has several profiles, a tab row names its window's profile
  (`Edge tab (Work)`, `Edge tab (Work, active) · …`), and a private window's tabs say `(InPrivate)` / `(Incognito)`.
  The profile comes from the window's title or accessible name (Edge: `… - Work - Microsoft​ Edge`, Chrome: `… - Google
  Chrome - Work`), else the profile button's name; it's worked out once per window (`BrowserWindowProfile.cs`).
  With `browserTabs.siteIcons` (on by default) a tab row shows the **page's own icon** (favicon) in place of the tab
  glyph once it's found, with the browser still on the corner chip. Icons come from the browser's own `Favicons`
  database: the active tab by its URL, other tabs by their title through `History`, else any icon of the same site.
- **Browser favorites** (from the older launcher; `search.providers.favorites`, on by default): the bookmarks inside
  bookmark folders named in `favorites.folders` (default `Launcher favorites`; any case, at any level of the bookmarks,
  subfolders included), from every profile of Edge and Chrome. Make such a folder in the browser to use them; without one
  nothing changes. They show from the first letter in their own "Favorites" section after Browser tabs (3 rows) and in
  the Tabs scope (`^`, which with an empty query lists them all), never with `@N`, and on the home screen only in Recent
  with `home.favorites` (off by default; the ones you've opened, by frecency). A favorite
  matches by name, then by address (scheme ignored, highlighted in the subtitle), then by its subfolder. The row has the
  site's icon (with `browserTabs.siteIcons`; a star until it's found) with the browser on the corner chip, the subtitle
  `Edge favorite · <subfolder> · example.com/page` (the profile's name is added, `Edge favorite (Work)`, when that
  browser has favorites in more than one profile; a profile still on its default name shows as the browser names it,
  Edge's `shortcut_name` "Work" rather than "Profile 1"), and a badge chip: `★ open · ws 11` when the page is open,
  `★ open? · ws 11` when only a page title another favorite also expects matched, `★ favorite` otherwise.
  - **Already open** (`favorites.detectOpen`, on): the address bar of each browser window's active tab (exact; the page
    or a page under it counts), and the titles the browser's `History` recorded for the favorite's URL and the pages
    under it, matched against background tabs' titles. History is read from a private copy (`cache\favorites\`, deleted
    with the rest of `cache\`). On Enter the launcher checks live, off the UI thread: each window's address bar, then
    each background tab with a matching title is selected in turn and the address bar read (up to 600 ms each), so two
    pages that share a title are told apart; when none is the page, the window's original tab is selected again.
  - **Enter** switches to the workspace and tab where it's open (only windows of the favorite's own profile, or whose
    profile can't be told, count); otherwise it focuses a window of that browser **and profile** (on this workspace
    first, then a shown one, then any, switching there) and opens the page in a new tab with
    `<browser>.exe --profile-directory=<profile> <url>`, so the browser's "last window of that profile" is the one just
    focused. When the profile has no window (only other profiles' or private ones), the page opens in a **new window**
    of its profile, on this workspace. A window whose profile can't be told is used as before. **Shift+Enter** opens it in a new browser window, **Ctrl+Enter**
    in a new tab even when it's open. Ctrl+K adds Copy URL and aliases. With `detectOpen` off, Enter always opens a new tab.
- **Explorer tabs** (from the older launcher; `search.providers.explorerTabs`, on by default): every tab of every File
  Explorer window GlazeWM manages, on any workspace and screen, matched by folder name and then by path (`projects` finds
  `…\Projects\launcher`, with the path highlighted in the subtitle). A row shows the folder's icon with Explorer's icon on
  the corner chip (the generic tab badge), `Explorer tab (active) · <path>` and the workspace chip. Enter switches to the
  window's workspace, selects the tab and focuses the window; Ctrl+K adds Open shell here › and Copy path, and → browses
  the folder. They have their own "Explorer tabs" section after "Browser tabs" and show in `^` and `<`. Network folders
  never get a shell icon lookup (an unreachable server would stall it). `::{…}` locations (This PC) have the tab's
  switch and workspace actions.
- **Folders:** Search for Home, Desktop, Downloads, Documents, Pictures, Music, or Videos and press Enter to open the folder in File Explorer. Results show the Windows icon and the current user's registered path, including redirected locations. Used folders can appear in recents.
- **Folders in Explorer tabs** (optional, from the older launcher; `folders.openIn`, Settings › General › Folders). By
  default (`window`) Enter on a folder opens a new Explorer window, as before. With `tab`, Enter on any folder result
  (known folders, indexed folders, shortcut-folder folders, recents and recently opened, rows while browsing) switches to an Explorer tab already
  showing it, on any workspace (this workspace's first, then one that's shown); otherwise it opens the folder in a new
  tab of an Explorer window, picked on the focused workspace first, then a workspace that's shown, then any (switching
  there); a new window only when no Explorer window is open or the tab didn't open. **Shift+Enter** opens a new window.
  The tabs are read again at Enter, so a tab navigated away since the launcher opened isn't used. No keystrokes are
  simulated (the tab strip's Add New Tab button, then `Navigate2`). Needs GlazeWM: without it, folders open in a window.
- **Shortcut folders** (from the older launcher; `indexedFolders`, Settings › Search › Shortcut folders; none by default,
  so nothing changes until you add one). Everything in those folders becomes a result: `.lnk` shortcuts to folders,
  network shares (`\\server\share`), files and apps, `.url` web links, and plain files; subfolders (4 levels) become
  groups, shown in the subtitle (`Folder · launcher shortcuts › Network · \\server\share\public`). Hidden and system
  files and `desktop.ini` are skipped; at most 2,000 items. They have their own "Shortcuts" section right after Apps
  (4 rows) and show in the Files scope (`?`, which with an empty query lists them all); on the home screen only as
  recents, never with `@N`. A row matches by name, then by its target (path or URL, highlighted in the subtitle), then
  by its group, or by an alias, and carries its folder's badge (`badge`, default `Shortcut`). GlazeIndex hits inside a
  shortcut folder are left out, so the `.lnk` files don't show twice (only while the provider is on).
  - **Network targets are never contacted** while indexing or searching: a `.lnk` is read for its stored target and
    never resolved, and a target that is a UNC path or on a mapped network drive is never checked on disk, never gets a
    shell icon (a glyph instead), and can't be browsed with →. A network shortcut folder itself is refused. Only Enter
    (or an action) reaches the share, and that runs off the UI thread.
  - **Enter:** a folder target opens like every folder result (`folders.openIn`, Shift+↵ new window); a network folder
    opens through `explorer.exe "<path>"`, so only Explorer waits for the server. A file or app shortcut opens the
    `.lnk` itself (its arguments and working folder are kept), a `.url` the page, a plain file with its default app or
    your Open with Enter rule; all through ShellExecute (no inherited handles).
  - **Kept current without polling:** a `FileSystemWatcher` per folder rescans 500 ms after a change (only changed
    links are read again); a folder that didn't exist is picked up the next time the launcher opens.
- **Files and folders anywhere** (from GlazeIndex, [`indexer.md`](indexer.md)): from 3 letters, the index's
  best 12 files and folders on the internal drives show below apps that match by name or word start (they rank as
  substring matches, above loose subsequence matches). The subtitle has the size (a folder's total) and the containing
  folder. Several words may match across the path: `dragon tooltips` finds `D:\Dragon Age Mods\Detailed Tooltips-248`.
  When the words aren't in the typed order along the path, a hit ranks as a "words in any order" match instead (below
  substring), so a weak file never becomes the top hit of a loose query; each word found in the name is highlighted.
  Folders come first; `node_modules`, `.git`, `AppData`, `Windows` and package caches are pushed down. Results arrive a
  few ms after the keystroke without blocking typing; the previous query's still-matching results stay meanwhile. Known
  folders (Downloads, …) are left to the folder provider. Recently opened files and folders show on the home screen.
  Without GlazeIndex the launcher works as before (one log line, then it retries every 15 s), and it starts GlazeIndex
  itself (`fileIndex.autoStart`, see Settings file).
- **Folder browsing:** → (caret at the end of the query) on any folder result (indexed folders, recents, Downloads and the
  other known folders) opens the folder inside the launcher; Ctrl+K still lists its actions. The search box shows the path
  as a chip (`…\Mods\Detailed Tooltips-248`), the chip at the right shows the sort, and the rows show size, file count and
  modified date. Typing filters: the folder's own items first (best match first), then matches anywhere below it with
  their path inside the folder (`in override`). Ctrl+S cycles the sort: name A–Z (folders first, the default), size
  (largest first), date (newest first); Ctrl+Shift+S reverses it (name Z–A still keeps folders first, smallest first,
  oldest first). The chip at the right names the order. The service sorts one way only, so a reversed listing is the end of
  its order turned around (a second request with an offset when a folder has more than 2,000 items). → on a subfolder goes in; ← or Backspace with an empty filter goes up, selecting the folder
  you came from, up to the drive root; Esc returns to the search and result you started from. Enter and every action work
  as on search results. Hidden and system items are left out; a folder lists at most 2,000 items (a last row says how many
  more, type to filter) and the deeper matches are capped at 40. Needs GlazeIndex; without it the list says so.
- **Send to a workspace:** add `@N` to the query, or press **Ctrl+1…9** on a result. One digit means slot N in the group of
  the monitor you were on when you opened the launcher (`@3` → `13` on the primary monitor, `23` on the next one), the same
  rule as Alt+N; two digits (`@23`) are taken literally. The launcher also opens on that monitor. By default your view follows the window; hold **Shift** to stay where you are
  (Hyprland's "silent"). The chip at the right of the search box shows the target (`→ ws 13`).
- **Aliases:** extra names for any result, so `codex` finds ChatGPT. Add one with Ctrl+K › **Add alias…**
  (see Result actions). An alias matches exactly or by prefix only (`codex`, `cod`; not `dex`), ranks like a name match of
  the same tier, and works with `@N` (`codex @3`). A name match of the same quality wins over the alias. When the alias is
  what found the result, it shows as a small tag after the title (`ChatGPT [codex]`) with the typed part highlighted.
  One alias has one target ("Move alias here" takes it from another). In All an alias also finds kinds that All leaves
  out (Keys, Clipboard), but never one whose provider is switched off; in a scope only that scope's results.
  What each kind's alias is saved under (its alias key):
  - Apps, known folders, favorites, shortcuts, commands, Windows actions, Settings pages and plugin items: their usage key,
    as before (`app:…`, `folder:…`, `fav:…`, `shortcut:…`, `cmd:…`, `set:…`, `plugin:…`). Always on.
  - The other kinds below only while "Aliases for every kind of result" is on (`aliasesEverywhere`, default on):
  - **Files and folders** (index hits, recent files, folder browsing): `path:<full path>`, compared ignoring case and a
    trailing `\`. The alias finds it whatever its name, while it exists: existence is checked in the background (a network
    path never blocks), so a file not checked yet shows a moment later; a deleted one doesn't show.
  - **Explorer tabs** share their folder's `path:` alias: it finds the open tab and the folder.
  - **Browser tabs:** the alias names the page (`url:<address>`), which needs the active tab's address (read when
    `matchUrls` or site icons are on, or when a page alias exists). It finds the tab while that page is the active tab of a
    window, and otherwise a row "Page · not open" that opens the address in the default browser. A background tab's alias
    names its page guessed from History (`browserTabs.inferUrls`); without a guess it has no URL, so no alias.
  - **Windows:** the alias goes on the window's app (`app:…`, so it finds the app and its windows), or on
    `win:<process>` for a window of no known app.
  - **Clipboard entries:** `clip:<id>`. Adding an alias pins the entry; Delete entry removes its aliases. An unpinned
    entry the limits removed leaves its alias "not found".
  - **Keys** (`!`): `key:<source>|<keys>|<commands>`; editing the binding in GlazeWM's config leaves the alias without a
    target.
  - No aliases: the calculator, Go to workspace, headers and "Show all" / "Try *…" rows.
- **Launcher settings:** Ctrl+, in the launcher, the "Launcher settings" command, or `GlazeLauncher.exe --settings` opens
  a normal window (the popup closes on blur, so settings can't live there). See Settings window.
- **Store suggestions never show.** Only apps installed for this user are results; Windows Search's Store ads for apps you
  don't have (Netflix and the like) are filtered out with the Store stubs (checked 2026-11-27: `netflix` finds nothing).

## Result actions

Every result has a list of actions. **Enter** runs the first (the default). **Ctrl+K**, or **→** with the caret at the end
of the query (except on folders, which → opens for browsing), opens the list for the selected result in place of the results; the search box shows the result as a chip
(`[icon] Claude › Move to workspace`) and filters the list as you type. Enter runs the selected action, → or Enter opens a
submenu (`›`), ← (empty filter) or Esc goes back a level, and Esc on the results closes the launcher. The footer under
the results is built from the selected result's actions: the default, Ctrl+K, and every action with a shortcut (for a
submenu without a summary hint, such as Open shell ›, its rows' shortcuts).

- **The filter also searches one level of submenus.** A submenu row shows as `Open shell here › Terminal as administrator`
  (or just its own title when that already starts with the submenu's, as in `Move to workspace 13`), and must match at
  least as a substring. So `admin` lists the three elevated shells, and `13` on a window lists "Move to workspace 13".
- **Ctrl+1…9 and Ctrl+0 run the first ten rows** of the list as shown (filtered or not), numbered on the left; with Shift
  they run the row's Shift variant. A submenu row opens, and End task is only armed (↵ confirms). Inside the list this
  replaces the result-list shortcuts on digits, so Ctrl+N labels aren't shown on rows; in a workspace submenu row N is still
  workspace N. On the result list Ctrl+1…9 still sends to a workspace.

| Result | Actions (shortcut) |
|---|---|
| App | Focus open window / Focus next open window, or Open (↵) · Open new window (Ctrl+↵, when open) · Open on workspace › (Ctrl+1–9 and Ctrl+0, +Shift stay) · Bring to this workspace (when a window is elsewhere) · Move to workspace › (when open) · Run as administrator (Ctrl+Shift+↵; programs and desktop Store apps, a muted row for UWP apps) · Open file location (Win32 apps only) |
| Window | Focus window (↵) · Bring to this workspace (Ctrl+↵, when elsewhere) · Move to workspace › (Ctrl+1–9 and Ctrl+0, +Shift stay) · Open file location · Open another as administrator · Restart as administrator (↵ twice) · Close window (Ctrl+W) · End task |
| With `@N` in the query | App: Open on workspace N (↵, Shift+↵ stay); window: Move to workspace N (↵, Shift+↵ stay) |
| The window in front (`#`, the home row) | Move to workspace › (↵ on the unfiltered list opens it; Ctrl+1–9 on the home row, +Shift stay) · Explorer only: its selection (Copy selected path / Copy N selected paths, one per line; one file: Open with ›, Run as administrator Ctrl+Shift+↵ for programs; Open selected in VS Code) and its folder (Open shell here › with Terminal Ctrl+↵, Copy folder path, Duplicate this folder, Open folder in VS Code) · Move to monitor › (with 2+ monitors: the workspace shown there; Shift+↵ stay) · Toggle floating · Toggle fullscreen · Minimize · Keep on top / Stop keeping on top · Copy title · Copy exe path · Open file location · Open another / Restart as administrator · Close window (Ctrl+W) · End task. A window GlazeWM doesn't manage (or GlazeWM not running) gets only Copy title, Copy exe path, Open file location, the administrator rows, Close (`WM_CLOSE`) and End task |
| Folder, command | Their default action (Open in File Explorer / Run); a folder with `folders.openIn = tab` also has Shift+↵ Open in new window |
| Windows action | Its action (↵; ↵ twice for Shut down, Restart, Sign out, Sleep, Hibernate, Empty Recycle Bin) · aliases |
| Indexed folder | Open (↵; with `folders.openIn = tab` in an Explorer tab, and Shift+↵ Open in new window) · Open shell here › (Terminal Ctrl+↵, Terminal as administrator Ctrl+Shift+↵, PowerShell 7, Command Prompt, each also as administrator) · Open file location · Copy path · Exclude from the index (↵ twice; GlazeIndex `exclude`: search skips it, its size still counts) or, on a folder shown as excluded while browsing, Include in the index again |
| Indexed file | Open (↵), or Open with *your Enter app* (↵) then Open with default app · Open file location (Ctrl+↵) · Open with › (see below) · Run as administrator (Ctrl+Shift+↵; `.exe`, `.bat`, `.cmd`, `.com`, `.msi`) · Open shell in its folder › (the same six rows) · Copy path |
| Every result that can have aliases (see Aliases) | Also, last: Add alias… (text entry) · Aliases › (when it has any; Enter on one removes it). Added by `SearchEngine.ActionsFor` from the result's `AliasKey` |
| Browser tab | Switch to tab (↵) · Bring window to this workspace (when elsewhere) · Move window to workspace › · Copy URL (when the URL is known; "Copy URL (guessed from History)" for a background tab) |
| Explorer tab | Switch to tab (↵) · Bring window to this workspace (when elsewhere) · Move window to workspace › · Open shell here › (the six shells, Terminal Ctrl+↵, as administrator Ctrl+Shift+↵; folders on this PC) · Copy path |
| Browser favorite | Open (↵: the tab where it's open, else a new tab; Shift+↵ Open in new window) · Open in new tab (Ctrl+↵, even when open) · Open in new window · Copy URL |
| Shortcut (shortcut folders) | Folder target: Open (↵, `folders.openIn`, Shift+↵ new window in `tab` mode) · Open shell here › (local only, Ctrl+↵) · Open file location · Copy path · Open shortcut location. File or app target: Open (↵, the `.lnk`) · for a local target the indexed file's other actions on the target (Open file location Ctrl+↵, Open with ›, Run as administrator Ctrl+Shift+↵ for programs, Open shell in its folder ›, Copy path); for a network target Open file location (Ctrl+↵) and Copy path · Open shortcut location. Web link: Open (↵) · Copy URL · Open file location (Ctrl+↵, the `.url`). Plain file: as an indexed file. All: aliases |
| Go to workspace | Switch to the workspace (↵) |
| Key (the `!` cheat sheet) | GlazeWM binding: Run (↵, its commands as written) · Copy keys · Copy command. Launcher key: nothing to run · Copy keys |
| Clipboard entry (`"`) | Paste (↵, into the window that was in front) · Copy only (Shift+↵) · for a Rich entry: Paste as plain text (Ctrl+Shift+↵; Shift: Copy as plain text) and Copy as plain text, swapped with Paste / Copy (as "Paste with formatting" / "Copy with formatting") by `clipboard.pastePlainByDefault` · Pin / Unpin · Delete entry (Ctrl+Delete, the launcher stays open) · Clear clipboard history: last hour / last day / all (↵ twice; pinned entries stay) |
| Plugin item | The plugin's actions for its type (its default on ↵; shortcuts it declares: Ctrl+↵, Shift+↵, Ctrl+Shift+↵, Ctrl+Delete, Ctrl+Backspace, Ctrl+letter except K J N P), then the built-ins of the type's base it offers: `path` as an indexed file or folder (Open, Open file location, Open with ›, Run as administrator, Open shell ›, Copy path), `url` (Open, Copy URL), `window` (as a window result), `text` (Paste, Copy only) · aliases. A plugin shortcut wins over a built-in's on the same keys |

- **Shortcuts work without opening the list:** a Ctrl chord is looked up in the selected result's actions and their
  submenus, so Ctrl+3 runs "Move to workspace 13". Shift added to a shortcut runs the action's "stay here" variant.
  A Ctrl+Enter or Shift+Enter that matches nothing falls back to the default (as before).
- **Move / Open on workspace ›** lists the slots on all connected monitors, including empty workspaces. The monitor
  you're on comes first, in slot order 1–9 and then 0. Rows show what is on each workspace (`chrome, Signal`, `empty`,
  `current`) and can be filtered by workspace label. Enter follows the window, and Shift+Enter stays on this workspace.
  From the results, Ctrl+digits still use the current monitor: Open on workspace for apps, Move to workspace for windows.
- On an **App** result with several open windows, **Move to workspace** moves the window Enter would focus.
  **Bring to this workspace** uses that window if it is elsewhere, or the first open window elsewhere in the snapshot.
  The two action rows show the chosen window's title. To move a particular window, select its **Window** result.
- On a **browser or Explorer tab**, **Bring window to this workspace** and **Move window to workspace ›** move the
  entire containing window, follow it, and select the tab from the result. The picker includes all connected monitors.
  Enter on the tab result still switches to the tab in place, and Explorer keeps Ctrl+Enter for its shell action.
- **Close window** asks the window to close (GlazeWM `close`, or `WM_CLOSE` without GlazeWM), so the app may ask to save.
- **End task** kills the window's process. It has no shortcut: the first Enter in the list turns the row into "Press ↵
  again to end X.exe (unsaved work is lost)" in red, the second runs it, and any other key cancels. It refuses the launcher's own
  process; elevated processes fail (logged).
- **Open file location** runs `explorer /select,` on the app's target exe or the window's exe. It isn't offered for
  packaged apps (their files are in `WindowsApps`, which Explorer can't open).
- **Open another as administrator / Restart as administrator** (windows; `WindowElevation.cs`, decisions agreed with the
  user 2026-12-07; `windowActions.runAsAdmin` turns both off). No shortcut: Ctrl+Shift+↵ on a window still falls back to
  Bring to this workspace. Both start what the window runs: its exe with its command line's arguments (read with
  `NtQueryInformationProcess` class 60 and limited query rights; the program part cut off as `CommandLineToArgvW` does; exe
  only when unreadable), in the exe's folder; arguments go on unchanged but are never logged (only how many). Packaged
  desktop apps (Windows Terminal) go through their AppsFolder item, as app results do, so without arguments. Not offered for:
  the launcher itself, `explorer.exe` (Windows restarts the shell unelevated), `ApplicationFrameHost.exe` and UWP apps (no
  elevation, same rule as app results), processes the launcher can't open, and windows already elevated: their subtitle
  says `Window · notepad · administrator` (`TokenElevation`, cached per window). When the token can't be read (elevation
  unknown) only Open another is offered.
  - **Open another** runs ShellExecute `runas`; the window stays. A declined prompt (1223) is logged, not an error.
  - **Restart** has the red second-Enter confirm, "Press ↵ again to restart notepad.exe as administrator (closes its
    window; unsaved work may be lost)", "closes all 3 windows" when the process has more (a browser, Terminal). The UAC
    prompt comes **first**: the launcher starts its own exe elevated as a helper (`GlazeLauncher.exe --restart-elevated
    <request>`, the request base64url JSON: file, arguments, folder, timeout, and the process plus its same-exe child
    processes, each with its start time so a reused process ID isn't mistaken). Declined: nothing was closed. Approved: the
    helper posts `WM_CLOSE` to the process's visible top-level windows (the app may ask to save), waits up to
    `windowActions.restartTimeoutSeconds` (60) for it and its children to end, then starts it elevated (no second prompt).
    Still running then (Cancel on "Save changes?"): no relaunch, and a tray notification says so; one also comes when the
    relaunch fails. Nothing is ended by force. The UAC prompt names GlazeLauncher, not the app. Order chosen because closing
    first loses the app when the prompt is declined, and starting the elevated copy first fails for single-instance apps
    (Chrome, VS Code, Terminal hand the start to the running copy). A single-instance app with another process of the same
    exe left running elsewhere (not a child) may still hand the elevated start to it.
- **Run as administrator** (Ctrl+Shift+↵, the Start menu's key) starts a new elevated instance, also when the app is
  already open. It is offered exactly where the Start menu offers it: Win32 entries whose target is an `.exe`, `.bat`,
  `.cmd` or `.msc` (not `.url`, `.pdf`, Steam links), and packaged apps with `System.AppUserModel.HostEnvironment` = 2
  (desktop-bridge apps: Terminal, Notepad, Paint, ChatGPT, Claude…). UWP apps (Calculator, Settings) show a muted
  "not possible for this Store app" row that keeps the shortcut, so Ctrl+Shift+↵ does nothing there instead of an ordinary
  launch; the footer skips inert actions. Both rules matched the shell's own verb list for all 295 AppsFolder entries
  (2026-11-28) and cost one property read per packaged app at index time. `Actions.RunAsAdmin` runs ShellExecute `runas`
  on `shell:AppsFolder\<id>` (the shortcut with its arguments); a Win32 entry whose item refuses the verb falls back to its
  target exe. It runs off the UI thread, because ShellExecute returns only once the UAC prompt is answered and the
  supervisor ends a UI that is unresponsive for about 11 s. Frecency is recorded like a normal launch. A cancelled UAC prompt
  is never an error: on the AppsFolder item ShellExecute reports success either way (nothing is logged), and on the exe
  fallback error 1223 is logged as `UAC prompt cancelled`.
- **Add alias…** turns the search box into a text field (`ChatGPT › Add alias…`). The row under it follows the text: `Add
  alias "codex"  for ChatGPT`, `Move alias "codex" here  from Notepad` when another result has it, or a muted line saying why
  it can't be saved (already this result's alias, contains `@`, longer than 40 characters, or `settings.json` has a JSON
  error). Enter saves it and shows the results for the new alias, so you see it work. Aliases are stored lower case with
  spaces collapsed.
- **Aliases ›** lists the result's aliases as "Remove alias …" rows; Enter removes one and the list stays open (it closes
  when the last one is gone).
- **Terminals in a folder** (`Actions.OpenShell`): Windows Terminal when its `wt.exe` alias exists (otherwise PowerShell
  takes the Terminal rows), PowerShell 7 when `pwsh.exe` is on PATH (otherwise Windows PowerShell), and cmd. Normally the
  folder is the working directory (`wt -d .`, nothing to quote); elevated starts ignore that, so then the folder goes on the
  command line (`wt -d "D:\\"`, `pwsh -NoExit -Command "Set-Location -LiteralPath '…'"`, `cmd /k cd /d "…"`). Elevated
  starts run off the UI thread, like Run as administrator; a cancelled UAC prompt is logged, not an error.
  Folders and files share one submenu row (`ActionKits.ShellMenu`): every shell has a normal row and an "… as administrator"
  row; typing `admin` in Ctrl+K lists all elevated ones (the filter searches submenus); Shift+↵ on a normal row also runs its
  elevated twin. Files open the shell in the file's own folder, so two `GlazeIndex.exe` results open in their two different folders.
- Close, End task, Open file location and the alias actions don't count towards frecency; workspace actions record usage for the target workspace.
- **Open with ›** (files; `OpenWith.cs`, design agreed with the user 2026-11-28): the user's apps for the extension first
  ("your app", from `openWith` in `settings.json`; a missing program shows as a muted "not found" row), then the apps
  Windows recommends for it (`SHAssocEnumHandlers` with `ASSOC_FILTER_RECOMMENDED`, the list of Windows' own Open with,
  Store apps included, run through `IAssocHandler.Invoke`; detail "Windows"; an app the user has a rule for isn't
  repeated), then **Choose an app…**: a text field that lists a typed full path to an `.exe`, matching Win32 apps from the
  catalog (shortcut target or a known-folder AppsFolder ID; `WindowsApps` programs are skipped, Windows' list covers
  Store apps) and up to 8 indexed `.exe` files (`<text> *.exe`, fetched in the background; the rows rebuild when they
  arrive). Enter on a candidate opens **Open once** · **Always offer for .md** · **Always offer, and use for Enter on .md**;
  the last two save a rule and open the file. A rule that is the Enter action makes the file's first two actions
  "Open with X" (↵) and "Open with default app". The first Enter rule for the extension wins, then one for `*`; a new Enter
  rule goes to the top of the list. Windows' handlers are enumerated on the UI thread and cached for a minute per
  extension. The submenu carries `ActionFlags.NoShortcuts`, so the footer and Ctrl-chord lookup never build it (only
  opening it, or filtering Ctrl+K, does).
- **Text-entry levels and keep-open actions** are general: a `ResultAction` with `Input` builds its rows from the typed text,
  `ActionFlags.KeepOpen` runs an action without hiding the launcher (then searches `ThenQuery`, or rebuilds the list), and
  `ActionFlags.Disabled` marks an informational row.

## Settings file

`%LOCALAPPDATA%\GlazeLauncher\settings.json` (`Settings.cs`). Everything in it is in use. The settings window edits it (see below). Every key is optional; a missing one means the default, which
is the launcher's behaviour from before the key existed.

```json
{
  "version": 1,
  "hotkey": "Alt+Space",
  "cheatSheetHotkey": "",
  "glazeSignalMode": "glazelauncher-open",
  "switchToEnglish": true,
  "aliases": { "codex": "app:<AppsFolder ID>" },
  "aliasesEverywhere": true,
  "indexedFolders": [ { "path": "C:/launcher shortcuts", "badge": "Shortcut" } ],
  "openWith": [
    { "name": "VS Code", "exe": "C:\\…\\Code.exe", "arguments": "\"{path}\"", "extensions": [".md", ".txt"], "enter": true }
  ],
  "workspaceOrder": "primaryFirst",
  "windowWidth": 720,
  "home": { "recent": 6, "recentlyOpened": 4, "openWindows": 40, "favorites": false },
  "search": {
    "openWindowsFirst": true,
    "providers": { "apps": true, "windows": true, "tabs": true, "explorerTabs": true, "favorites": true, "shortcuts": true, "folders": true, "files": true, "commands": true,     "keys": true, "windowsActions": true, "settingsPages": true, "calculator": true, "paths": true, "env": true },
        "sectionSizes": { "windows": 5, "apps": 4, "shortcuts": 4, "tabs": 3, "explorerTabs": 3, "favorites": 3, "commands": 3, "settings": 3, "files": 5, "keys": 0, "calculator": 1, "paths": 6, "env": 0 }
  },
  "folders": { "openIn": "window" },
  "browserTabs": { "matchUrls": true, "siteIcons": true, "inferUrls": true },
  "favorites": { "folders": ["Launcher favorites"], "detectOpen": true },
  "navigation": { "emacsKeys": true },
  "windowActions": { "runAsAdmin": true, "restartTimeoutSeconds": 60 },
  "frontWindow": { "enabled": true, "homeRow": false },
  "preview": { "enabled": true, "width": 360, "position": "auto", "clipboard": true, "tabCaptures": true },
  "focusBorder": { "enabled": true, "color": "", "width": 3, "cornerRadius": 8 },
  "presentMode": { "display": "focus", "displayName": "", "position": "bottom", "size": "medium", "idleSeconds": 3, "keepUntilNextKey": false, "maxLines": 4, "windowsShortcuts": true, "clickRipple": true, "outcome": true }
}
```

- `presentMode` (`PresentMode.cs`): present mode's overlay (see Using it). There is no on/off here on purpose: present
  mode always starts off, so its keyboard hook never comes back by itself after a restart. `display`: `focus` (the
  default), `primary`, or a monitor's device path (`\\?\DISPLAY#…`, from `QueryDisplayConfig`); `displayName` is its label
  when it was picked, for the settings page while it's missing. `position`: `bottom` (the default) or `top`. `size`:
  `small`, `medium` (the default) or `large`. `idleSeconds`: 1–60 (default 3). `keepUntilNextKey`: `false` by default; `true`
  never fades key lines (a lone "Present mode on" still fades). `maxLines`: 1–8 (default 4). `windowsShortcuts`, `clickRipple` and `outcome`: on by default. Unknown values fall back to the defaults;
  numbers are clamped. A change applies at once (the lines showing are cleared).

- `focusBorder` (`FocusBorder.cs`): the focused-window border (see Using it). `enabled` (default `true`, on
  Windows 10 and 11 alike; GlazeWM's own borders are off in its config). `color`:
  `#rrggbb`, or `#rrggbbaa` for a see-through border; empty (the default) takes GlazeWM's
  `window_effects.focused_window.border.color` (read at start and on GlazeWM's `user_config_changed`), then `#8dbcff`.
  `width`: pixels at 100 % scaling, 1–12 (default 3), scaled by the monitor's DPI; keep it under half of GlazeWM's
  `inner_gap`, or the ring reaches over the next window. `cornerRadius`: pixels at 100 % scaling, 0–24 (default 8, Windows
  11's window corner; 0 is square): the ring's inner edge has this radius and its outer edge this plus the width. On
  Windows 10 the windows are square, so only the outer edge shows rounded (the window covers the rest). A change applies
  at once.

- `hotkey` (`Hotkey.cs`): Ctrl, Alt or Win (Shift optional) with one key, any case: `Ctrl+Alt+K`, `Win+Space`,
  `Ctrl+Shift+F2`. The launcher's workspace keys (Alt+0–9, Alt+Shift+0–9, Ctrl+Alt+R) are refused. At start a key
  another program holds is retried every 5 s, as Alt+Space always was; an invalid value falls back to Alt+Space. A hand
  edit takes effect at once if Windows lets the launcher register the new key; otherwise the old key stays (logged, and
  shown on the General page).
- `cheatSheetHotkey` (default `""`, none: nothing changes until set): opens the launcher in the Keys scope (`!`), or
  closes it when it already shows the keys (see "Keyboard shortcuts" in Using it). Same form and rules as `hotkey`, and
  it can't be the launcher hotkey. Trimmed on load; `null` means `""`. Registered, retried and re-applied on hand edits
  like `hotkey`; an unusable value registers nothing (logged, and shown on the General page).
- `navigation.emacsKeys` (default `true`): Ctrl+J / Ctrl+N move the selection down and Ctrl+P up (see Using it).
- `windowActions.runAsAdmin` (default `true`): Ctrl+K on a window offers Open another as administrator and Restart as
  administrator, and an elevated window's subtitle says `administrator` (see Result actions). `false`: window results
  are exactly as before. `windowActions.restartTimeoutSeconds` (5–600, default 60): how long Restart waits for the app
  to close before giving up without relaunching it. Both are read when a window's actions are built.
- `frontWindow.enabled` (default `true`): `#` opens the actions of the window that was in front, Alt+Shift+0–9 with the
  launcher open moves it, and `@N` adds its "Move … to workspace N" row (see Using it). `false`: `#` is searched as text
  (it stays one of the launcher's own prefixes, so no plugin takes it) and Alt+Shift+0–9 with the launcher open only
  switches workspace, as before. `frontWindow.homeRow` (default `false`): the "This window" row at the top of the home
  screen; off keeps the home screen and Enter on an empty box as they were. Both are read when used.
- `preview` (`WindowPreview.cs`, `PreviewWindow.cs`): the window preview beside the launcher (see Using it). `enabled`
  (default `true`); `false` keeps the launcher as it was. `width`: DIPs, 220–720 (default 360), the most it gets; it
  shrinks to 220 before another place is tried. `position`: `auto` (the default: right, else left, else below), or
  `right`, `left` or `below` only (no preview when that place has no room); anything else is `auto`. `clipboard`
  (default `true`): also preview the selected clipboard entry (`ClipboardPreview.cs`); `enabled` off turns it off too. Read on each
  selection change. `tabCaptures` (default `true`, needs `enabled`): screenshots of browser tabs while in front, so a
  background tab previews as itself (see Using it); in memory only, never of private windows; turning it off clears them.
- `fileIndex.autoStart` (default `true`): when GlazeIndex can't be reached (at launcher start, or a search or browse
  request), start `GlazeIndex.exe --user` (no admin), at most once a minute (`IndexStarter.cs`). Where an older GlazeIndex
  service still serves the pipe, GlazeIndex refuses to start and logs why (see indexer.md, "Moving from the service").
  `fileIndex.exePath` (default empty) names the exe; empty tries `GlazeIndex.exe` next to
  the launcher, then `%LOCALAPPDATA%\Programs\GlazeIndex\GlazeIndex.exe`. A missing exe is logged once.
  `false`: those chords do nothing, as before. Read on each key press.
- `glazeSignalMode`: the GlazeWM binding mode whose activation toggles the launcher (see "Opening it through GlazeWM"
  in Using it). Default `glazelauncher-open`; trimmed on load; `""` turns it off; `null` means the default. Read on each
  GlazeWM event, so a change applies at once. Without the GlazeWM keybinding nothing turns the mode on, so the default
  changes nothing by itself.
- `switchToEnglish`: switch the keyboard to English while the launcher is open and back when it closes (see Using it).
  Default `true`, the one new key whose default changes behaviour: the user relied on it in the older launcher.
- `windowWidth`: the launcher's largest width in DIPs, 560–1200. Applied when it next opens; a small screen gets less
  (see Alt+Space above).
- `indexedFolders` (default `[]`, no shortcut folders: results as before): the shortcut folders (see Using it), each
  `{ "path": "<local folder>", "badge": "<text>" }`; `badge` is optional (blank or missing = `Shortcut`). Paths are
  trimmed, blanks and repeats (any case, trailing `\` ignored) dropped on load; `null` means `[]`. Network folders and
  folders that don't exist are skipped (a missing one is picked up once it exists). A change rescans at once.
- `folders.openIn`: `"window"` (the default, the behaviour before the key: Enter on a folder opens a new Explorer
  window) or `"tab"` (the older launcher's way: an Explorer tab already showing it, else a new tab, else a new window;
  Shift+Enter a new window). See "Folders in Explorer tabs" in Using it. Any case; anything else means `window`. Read
  when a folder's actions are built, so a change applies at once.
- `browserTabs.matchUrls` (default `true`): read each browser window's address bar when the launcher opens; the active
  tab then matches by URL (scheme ignored) and shows it in its subtitle. `false`: tab rows are exactly as before (titles
  only, `Chrome tab`); the address bar is then read only for `siteIcons`. Read on each search and refresh, so a change
  applies at once.
- `browserTabs.siteIcons` (default `true`): tab rows show the page's favicon (see Using it). The browser keeps its
  `Favicons` and `History` databases locked, so the launcher copies them per browser profile (every profile in the
  browser's `Local State`) to `%LOCALAPPDATA%\GlazeLauncher\cache\<browser>-<profile>\`, at most once a minute and only when
  they changed, and reads the copies. They hold browsing history, so `cache\` is deleted when the launcher exits (also
  before a crash replacement, and at start for leftovers of a killed run) and as soon as this is turned off. `false`:
  nothing is copied or read and rows show the tab glyph as before. Favorite rows follow this setting too (their site icon).
- `browserTabs.inferUrls` (default `true`): guess background tabs' URLs from History (see Using it, Browser tabs). Reads
  the same private copies of each profile's `History` as `favorites.detectOpen` (`cache\favorites\`, at most once a
  minute, only when changed); they're deleted on exit and once both settings are off. Shown and matched only with
  `matchUrls` on; aliases and Copy URL use the guess either way. `false`: background tabs are as before.
- `favorites.folders` (default `["Launcher favorites"]`): bookmark folder names whose bookmarks become results, matched
  by name (any case) at any level of the bookmarks, subfolders included, in every profile of Edge and Chrome. Trimmed,
  blanks and repeats dropped on load; `null` means the default; `[]` means no favorites. Read when the launcher opens.
  A browser's `Bookmarks` file is parsed again only when it changes.
- `favorites.detectOpen` (default `true`): tell whether a favorite is open (badge) and go to its tab on Enter (see Using
  it). Reads the active tabs' address bars (also when `browserTabs.matchUrls` is off, while there are favorites) and a
  private copy of each profile's `History` in `cache\favorites\` (at most once a minute, only when changed; deleted with
  `cache\` on exit and as soon as this and `browserTabs.inferUrls` are both off). `false`: no History is read for favorites, the badge only says `★ favorite`, and
  Enter always opens a new tab.
- `home`: rows per part of the home screen (empty query, All scope): `recent` (the launcher's own recents, 0–20),
  `recentlyOpened` (Windows' Recent items, 0–20), `openWindows` (the window switcher, 0–200). 0 hides that part.
  `favorites` (default `false`): browser favorites you've opened compete for the Recent rows by frecency, like apps and
  commands (with their `★` badge); off leaves them out of Recent as before. Settings › General, "Favorites in Recent".
  Browser tabs never show in Recent (their usage is counted per browser, and a tab is gone once closed).
- `search.openWindowsFirst`: within one match tier, open windows (other workspaces, then this one) rank above apps and
  commands. Off: the tier, then the score (match, provider priority, frecency) decide alone. The home screen and empty
  scope lists still list open windows by workspace.
- `search.providers`: a provider that's off isn't searched (or refreshed) anywhere. A scope chip whose providers are all
  off is hidden, and its prefix types as a normal character (`folders` and `files` both stand behind `?`; `windows`,
  `tabs` and `explorerTabs` behind `<`; `tabs`, `explorerTabs` and `favorites` behind `^`). Go to workspace (`@N`) has no switch.
  `tabs` is Chrome and Edge, `explorerTabs` File Explorer (default on: Explorer tab rows appear in searches; nothing else
  changes), `favorites` browser favorites (default on; with no bookmark folder of the configured names it shows nothing
  and doesn't keep the `^` chip on its own), `shortcuts` the shortcut folders (default on; behind `?`; with no
  `indexedFolders` it shows nothing and doesn't keep the `?` chip on its own; off also shows GlazeIndex hits inside the
  folders again), `keys` the keyboard-shortcut cheat sheet (default on; behind `!`; off hides the Keys chip, and a typed
  `!` is then plain text). Turning `keys` off also stops the config.yaml check on open. `windowsActions` the Windows
  actions (default on; behind `>`, sharing the Commands section and its size; off also stops the Recycle Bin check on open).
  `clipboard` clipboard history (default on; behind `"`, plus the three "Clear clipboard history" commands under `>`; off
  stops listening and deletes the history: `clipboard.db` and `clipboard-images\`). `settingsPages` Windows Settings pages
  and classic tools (default on; behind `$`; off hides the Settings chip and stops the policy check on open). `calculator`
  the calculator (default on; behind `=`; off hides the chip and the row in All). `paths` typed paths (default on; in All
  and behind `?`). `env` environment variables and folders (default on; behind `%`; off hides the Env chip, and a typed
  `%` is then plain text, so `%appdata%\Code` in All is a typed path).
  A later provider gets its switch the same way: a property, a key and one `ProviderSwitches.ByKey` row, and one row on
  the Search page.
- `search.sectionSizes`: rows per section in the All scope (0–20). 0 keeps that kind out of All entirely, the top hit and
  the home screen included; it shows only through its prefix or chip. `files` is the "Files and folders" section, shared by
  the known folders and GlazeIndex; the index is asked for 12 results, or one more than a larger section. `explorerTabs`
  is the "Explorer tabs" section (its own, so the browser tabs' section and size are unchanged); `favorites` the
  "Favorites" section, between them; `shortcuts` the "Shortcuts" section, right after Apps (4); `settings` the "Settings"
  section (Windows Settings pages and classic tools), after Commands (3); `keys` the "Keys" section,
  **0 by default** (keyword-only: keys show only after `!`); `clipboard` the "Clipboard" section, last, **0 by default**
  (copied text shows only after `"`); `calculator` the calculator's row pinned on top of All for typed math, **1 by
  default** (it's one row; any size above 0 shows it, the Search page offers 0–1), 0 = only after `=`; `paths` the "Paths"
  section (typed paths), first, 6; `env` the "Environment variables" section, after Files, **0 by default** (only after `%`).
- `search.sectionOrder` (absent by default = the built-in order, plugin searches after it): the order of the sections in
  All, as keys: `paths`, `windows`, `apps`, `shortcuts`, `tabs`, `favorites`, `explorerTabs`, `commands`, `settings`, `files`,
  `env`, `keys`, `clipboard`, and `plugin:<plugin id>:<search id>` for a plugin search (`SectionOrder` in `Settings.cs`). Only the
  sections move: the top hit is still the best match from any section, the calculator's row stays on top, and the scope
  chips keep their order. A built-in section missing from the list goes back after the one it follows by default; a plugin
  search not in the list goes at the end; a saved plugin search that isn't connected keeps its place. Built-in names are
  matched in any case; unknown names and repeats are dropped on load, and the default order is stored as absent.
- `clipboard`: `keepAfterRestart` (`true`; `false`: on disk only while the launcher runs, deleted at quit and start),
  `maxSizeMB` (1024, 10–1,048,576: database plus images), `keepEntries` (0 = no limit, up to 10,000,000), `keepDays`
  (0 = no limit, up to 36,500), `images` (`true`), `files` (`true`), `richText` (`true`: keep a text copy's HTML and RTF,
  up to 8 MB each), `pastePlainByDefault` (`false`; `true`: Enter pastes a Rich entry as plain text and Ctrl+Shift+Enter
  with its formatting), `excludedApps` (process names without `.exe`, any
  case; default `KeePass`, `KeePassXC`, `1Password`, `Bitwarden`). The text-only history's `persist`, `maxEntries` and
  `maxAgeDays` are ignored and dropped on the next save (the new defaults apply). See Using it, Clipboard history.
- `plugins` (default `{}`: every plugin on with its own defaults): by plugin id, `{ "enabled": true, "searches": { "<search id>":
  { "sectionSize": 3, "prefix": "{" } } }`. `sectionSize` 0–20 (clamped; 0 = only through its chip or prefix), `prefix` one
  character (`""` = none; longer text keeps its first character; one that's taken is ignored). Missing values use the plugin's
  own. Off: the plugin is told, its lists are dropped and its chips go; a stdio plugin's process is stopped. See
  [`plugins.md`](plugins.md), How results appear.
- Out-of-range numbers are clamped on load; `null` sections are filled with defaults.

- `openWith`: in order. `arguments` fills `{path}`, `{folder}` (a drive root as `D:\.`) and `{name}` (default `"{path}"`);
  the program starts in the file's folder. `extensions` are stored lower case with the dot (`md`, `*.md` → `.md`); `*`
  means every file. Rules without `exe` are dropped on load.
- `workspaceOrder`: `"primaryFirst"` (the default: group 1, `11`–`19`, is the Windows primary monitor, the others follow
  left to right) or `"leftToRight"` (every monitor by position, the primary too), for a GlazeWM config that binds
  `11`–`19` to the leftmost monitor. A change re-syncs the workspaces at once. See Workspace manager.

- Alias targets are a result's alias key (`AliasKinds`): its usage key for apps, folders, favorites, shortcuts, commands,
  Settings pages and plugin items (the same IDs `usage.json` uses), and `path:`, `url:`, `win:`, `clip:` and `key:` for the
  kinds behind `aliasesEverywhere` (see Using it, Aliases). Hand edits of the alias may use any case; `AliasBook`
  normalizes. An alias whose target is gone (an uninstalled app, a deleted file) is kept and ignored.
- `aliasesEverywhere` (default `true`): aliases for files and folders, Explorer tabs, pages, windows, clipboard entries
  and keys. Off: those kinds offer no Add alias… and their saved aliases don't match, but stay in the file.
- Written with defaults when missing. Reading allows comments and trailing commas. Keys this build doesn't know are kept
  on save (`[JsonExtensionData]`).
- Edits by hand are picked up by a file watcher (300 ms debounce; the launcher's own writes are ignored). A file with a
  JSON error is logged and left alone: the last good settings stay, and `SettingsStore.Update` refuses to save until it's fixed.
- Saves are atomic (temp file, then replace).

## Settings window

`SettingsWindow.xaml(.cs)`: a normal, resizable window in the launcher's palette with a dark title bar
(`Native.DarkTitleBar`). One at a time (`App.OpenSettings`); opening it hides the launcher; Esc closes it unless a text
field has focus. GlazeWM tiles it like any window. Every change is saved at once; "Edit settings.json ›" at the bottom left
opens the file. A change to `settings.json` from elsewhere (a hand edit, Ctrl+K › Add alias) reloads the pages unless a
field is being typed in. Pages (agreed with the user 2026-11-28; Workspaces comes later, see the backlog). General opens first:

- **General:** the launcher hotkey: the current one, Change… (or Enter on the field) waits for "the new keys" (the current
  hotkey is released meanwhile, so pressing it again reaches the field; Esc or leaving the field cancels; a refused
  combination says why and keeps waiting), Reset to Alt+Space, and a status line (what opens the launcher, or that another
  program holds the keys and the old hotkey stays). Keyboard shortcuts hotkey (`cheatSheetHotkey`): the same field and
  key capture, "None" when unset, Change… and Clear, with its own status line. Open through GlazeWM: the binding-mode name (`glazeSignalMode`;
  saved on leaving the field or Enter, trimmed; empty turns it off). Keyboard: "Switch the keyboard to English while the
  launcher is open" (`switchToEnglish`) and "Ctrl+J and Ctrl+N move the selection down, Ctrl+P up"
  (`navigation.emacsKeys`). Folders: "Open folders in an Explorer tab" (`folders.openIn`, off = `window`). Window results:
  the Run as administrator switch (`windowActions.runAsAdmin`) and Restart's wait in seconds
  (`windowActions.restartTimeoutSeconds`). The window in front: "Act on the window that was in front…"
  (`frontWindow.enabled`) and "Show it as a This window row…" (`frontWindow.homeRow`). Window preview: "Show a live
  preview of the selected window…" (`preview.enabled`), "Also preview the selected clipboard entry…"
  (`preview.clipboard`), "Keep screenshots of browser tabs…" (`preview.tabCaptures`), its width (`preview.width`) and where it goes: four boxes that
  act as one choice (`preview.position`). Home screen: the three row counts (`home.recent`, `home.recentlyOpened`,
  `home.openWindows`) and "Favorites in Recent" (`home.favorites`).
  Window width. Focus border: "Draw a border around the focused window" (`focusBorder.enabled`), its thickness and
  corner radius, and its colour: a field with a swatch showing the colour in use (`#rrggbb` or `#rrggbbaa`; saved on
  leaving the field or Enter; empty, or leaving GlazeWM's colour as shown, keeps following GlazeWM) and "Use GlazeWM's
  colour".
  The three home-screen sizes, and "Open windows first".
  Numbers save when the field loses focus or on Enter, clamped to their range.
- **Search:** one row per provider (Apps, Open windows, Browser tabs, Browser favorites, Explorer tabs, Known folders,
  Files and folders, Shortcut folders, Typed paths, Environment variables, Commands, Windows actions, Windows Settings, Calculator, Keyboard shortcuts, Clipboard history) with its switch, its rows in All (Known folders share the Files row, Windows actions the Commands row) and its prefix; then
  plugins and the order of the sections in All (below).
- **Present mode** (`SettingsWindow.Present.cs`): "Present mode is on" (runtime only, the same as the tray menu's item;
  never saved), then Display: Follow focus, Primary display, and each connected display ("Display 2 · HP E27 G5 ·
  1920×1080 · 100 %", with "On the left" / "In the middle" / "On the right" under it to tell twins apart); a picked display
  that isn't connected stays listed as "missing" with a note that focus is followed. Then Look: position (a Bottom / Top button), size (Small / Medium / Large), the idle seconds and the
  line limit (numbers, saved on leaving the field or Enter, clamped), "Keep the lines until the next key"; What shows: Windows shortcuts, the outcome, the click
  ripple; and a note on the limits.
- **Clipboard** (`SettingsWindow.Clipboard.cs`): the history's switch (the same as the Search page's row), "Keep it after
  the launcher or the PC restarts", images, copied files, the formatting of copied text (`clipboard.richText`), "Paste
  plain text by default" (`clipboard.pastePlainByDefault`); the size limit (a number and an MB / GB button, saved on leaving the
  field, Enter or switching the unit) with the space in use (`Using 312 MB of 1 GB · 12,345 entries · 210 images · 3
  pinned`, updated as the history changes); entries and days kept (0 = no limit); the programs never recorded (Add /
  Remove, Enter adds); and Clear the last hour / the last day / everything (a second click within 4 s clears; pinned
  entries stay).
  Plugins (`SettingsWindow.Plugins.cs`): each plugin that is connected (or was, since the launcher started), has a manifest
  or has settings, with its switch,
  its id and state (`connected · 2 instances`, `running`, `not running`, `off · …`, `not answering`, a declaration error)
  and declaration warnings, and per search its rows in All and its prefix (saved on leaving the field or Enter; the tooltip
  says the plugin's own prefix). Rebuilt when plugins connect or disconnect.
  Order in All (`search.sectionOrder`): every section in its current order (built-in ones, then each plugin search with its
  plugin's name), each with its rows in All, "0 rows: not in All", "off", "plugin off" or "not connected", and its prefix as
  a tag; Move up / Move down (or Alt+↑ / Alt+↓ in the list) save at once, Reset to default clears the setting.
  Browser tabs: "Match tabs by URL" (`browserTabs.matchUrls`), "Guess background tabs' URLs from History"
  (`browserTabs.inferUrls`) and "Show site icons" (`browserTabs.siteIcons`, tabs and
  favorites). Favorites: the folder names (`favorites.folders`) as a list with a name box, Add (or Enter) and Remove, and
  "Detect open favorites" (`favorites.detectOpen`). Shortcut folders: the folders (`indexedFolders`) as a list with each
  one's badge as a tag, Add folder… (a folder picker; a network folder is refused with the reason) and Remove, and the
  selected folder's badge (saved on Enter or leaving the field; empty = `Shortcut`).
- **Open with:** the rules as a list (name, file types, program, an "↵ Enter" tag), Add app… (a file picker; the name
  comes from the exe's description), Remove, Move up / down, and an editor for the selected rule: name, program (Browse…),
  arguments, file types (`txt, md` or `*`), "Use for Enter on these files". A field saves when it loses focus or on Enter.
- **Aliases:** "Aliases for every kind of result" (`aliasesEverywhere`), a Filter box (alias, target or kind), every
  alias with what it points to (`→ ChatGPT`, a file's full path; "(not found)" when its provider doesn't know it, "(off: …)"
  for a kind switched off) and its kind as a tag, rename (↵ or Rename; refused when another result has that alias), remove,
  and **Remove not found** for the kinds where not found means gone (files known to be missing, clipboard entries,
  commands and Settings pages; not apps, favorites, shortcuts, keys or plugin items, which may only be unavailable for
  now). The page looks again 2 s after it's shown, once the background file checks are in. The `>` command **Aliases**
  opens this page.
- **File index:** GlazeIndex's settings through its pipe (`IndexClient.Settings.cs`: `status`, `settings`,
  `settings.set`, `drive`, `exclude`): drives as check boxes with file system, free space, state and entries (unsupported
  ones greyed with the reason), excluded folders (Add folder… / Remove), demoted names anywhere and at the drive root
  (comma separated, Save names), and "Show hidden and system files in search". Without GlazeIndex it says so and how to
  start it; Refresh retries at once (a fresh client, no back-off). At the top,
  "Start GlazeIndex for this user (no admin) when it isn't running" (`fileIndex.autoStart`), shown even when the index
  is down.

## Workspace manager

`WorkspaceManager.cs` (no dependency on the launcher UI). The launcher owns the workspace keys while GlazeWM is
connected, and releases them when it isn't, so Alt+digits stay free for other apps without GlazeWM.

- **Groups:** each monitor owns ten workspaces, slots 1–9 and 0 (`11`–`19` and `10`). Group 1 (`11`–`19`) is the Windows primary monitor; the others follow
  left to right, then top to bottom (`21`–`29` … `61`–`69`). With the `workspaceOrder` setting `leftToRight`, the primary
  isn't moved to the front: group 1 is the leftmost monitor. `WorkspaceGroups.Assign` computes this from GlazeWM's monitors.
- **The monitor you're on** (`WorkspaceGroups.TargetMonitor`): the monitor holding the foreground window, or the one under
  the cursor when the desktop or taskbar is in front. GlazeWM's own focused monitor doesn't change when you click an empty
  desktop, because its focus follows windows; that used to send Alt+N to the wrong screen.
- **Keys:** Alt+N (N = 1…9 or 0) focuses slot N of that monitor's group; a GlazeWM config without the `N0` workspaces just ignores Alt+0. Alt+Shift+N moves the foreground window there and follows it (with
  the desktop in front it only switches). Ctrl+Alt+R re-syncs. Each is a `RegisterHotKey`, so no process starts per key press.
- **Sync** runs when the launcher connects, after `monitor_*` events (1.2 s debounce, and only once Windows and GlazeWM report
  the same number of monitors, retried for up to 10 s), after `user_config_changed`, and on Ctrl+Alt+R or the Sync command:
  1. Writes each group's GlazeWM monitor index into the `&groupN_monitor` anchors in `config.yaml` (groups without a monitor
     point at the primary) and reloads the config if anything changed. Atomic replace; the old file is restored if GlazeWM
     rejects the new one.
  2. **Merges** workspaces whose group has no monitor into the same slot of group 1 (`22` → `12`). If that slot isn't
     active, the workspace is renamed (`update-workspace-config --name`), which keeps its layout; otherwise its windows move.
  3. **Restores** merged windows when their monitor is back: windows still on the workspace they were merged into go back;
     windows the user moved since stay. A merged workspace that holds only those windows is renamed back.
     The memory is `%LOCALAPPDATA%\GlazeLauncher\workspace-merges.json` (window ID → origin and target), so it survives a
     launcher restart, but not a GlazeWM restart (window IDs change).
  4. Moves active workspaces that sit on another group's monitor to their own with `move-workspace --direction` (whole
     workspace, layout kept), one neighbouring monitor per step.
  5. **Re-tiles windows the display change maximized.** Some apps maximize themselves when the screen setup changes (seen
     with Chrome), and GlazeWM takes a maximize as fullscreen, so the window covers its workspace and new windows tile behind
     it. Window states are captured at the first `monitor_*` event of a burst (the client's snapshot is still from before
     it); windows that were tiling then and are fullscreen now get `set-tiling`. If an app maximized itself before GlazeWM
     reported the monitor change, this misses it (Alt+F twice fixes it by hand).
  6. **Removes workspaces left empty by a merge.** GlazeWM only deletes an empty workspace when it's switched away from, so
     the manager visits each one and then returns to the workspace you were on.
  7. `wm-redraw`, then a **settle watch** for 30 s (checks at 1, 2, 3, 5, 8, 13, 20 and 30 s): after a display change,
     Windows and some apps (Jellyfin, a Qt app) move windows back to where they were on that monitor setup, sometimes long
     after GlazeWM has laid them out, and GlazeWM doesn't put them back. Each check compares `GetWindowRect` of tiled
     windows on displayed workspaces with GlazeWM's position (16 px tolerance for the invisible borders), and looks for
     uncloaked windows on hidden workspaces; if anything is off it logs it and runs `wm-redraw`. The watch runs after every
     sync that saw a display change or was forced (connect, config reload, Ctrl+Alt+R); a newer watch replaces an older one.
- GlazeWM can stop answering IPC for a few seconds during a display change; a sync that times out retries after 2 s.
- A `monitor_updated` event that doesn't change any monitor's position or size doesn't trigger a sync.

## How it works

| File | Role |
|---|---|
| `App.xaml.cs` | The process's lifetime: single instance (mutex `Local\GlazeLauncher.Instance`), named-pipe server `GlazeLauncher` (current user only; a client that sends nothing within 2 s is dropped; a pipe that can't be served is logged once and retried with back-off), the pipe's commands, the detached relaunch, crash recovery and quitting |
| `App.Composition.cs` | The composition root (`Compose`): the parts and how they're wired, in order (settings, providers, window, hotkeys, pipe), with named settings reactions; the launcher hotkey and the optional Keys hotkey through two `HotkeyService`s (each refuses the other's key, but a hand edit may swap them: `Partner`) |
| `FocusBorder.cs` | The focused-window border. `FocusBorderLayout.For` (pure, tested): the ring around the window's visible frame (`DWMWA_EXTENDED_FRAME_BOUNDS`, not `GetWindowRect`, which has Windows 10's invisible resize borders), cut to its monitor, none for a maximized or monitor-filling window. `FocusBorder`: one raw Win32 popup (`WS_EX_LAYERED | TRANSPARENT | TOOLWINDOW | NOACTIVATE`, `WM_NCHITTEST` → transparent, DWM transitions off), Four strips (`Pieces`: top and bottom, `width + radius` tall, hold the corners; the sides are straight), each cut to the monitor. `Paint` fills a strip's premultiplied BGRA pixels from the signed distance to the outer (radius + width) and inner (radius) rounded rectangles at each pixel's centre, so the curves are anti-aliased. `FocusBorder`: four raw Win32 popups (`WS_EX_LAYERED | TRANSPARENT | TOOLWINDOW | NOACTIVATE`, `WM_NCHITTEST` → transparent, DWM transitions and rounding off), each showing its strip with `UpdateLayeredWindow` (per-pixel alpha) from a DIB kept in a memory DC: a strip is repainted only when its size, the width, the radius or the colour change, so a move only moves it. Around a 2560×1440 window the four bitmaps are about 250 KB in all (a full-window bitmap would be about 14 MB). It goes right below the target (`hWndInsertAfter` = target): the ring shows in the gap and windows above the target still cover it. `Track` takes GlazeWM's focused window; out-of-context WinEvent hooks on the target's process (location change, show/hide/destroy, cloak/uncloak, minimize) update or hide it. Thickness and radius from `GetDpiForMonitor`. `GlazeBorderColor` reads GlazeWM's config. Wired in `App.StartFocusBorder` |
| `WindowPreview.cs`, `PreviewWindow.cs`, `MainWindow.Preview.cs` | The preview beside the launcher. `IPreviewSubject`: a window (`PreviewTarget`) or a clipboard entry (`ClipboardPreviewTarget`), compared with `Equals`. `PreviewTargets` (pure, tested): which window a result previews (`ResultItem.Preview`, set by the providers), with a note for a background tab or an app with several windows. `PreviewFit` (pure, tested): right, left or below the launcher in physical pixels, from its rectangle, the work area, the DPI scale and the window's shape; `PreviewTiming`: 150 ms before the first preview, 60 ms to swap or hide. `PreviewWindow`: an opaque WPF window (a DWM thumbnail draws into an HWND's client area), owned by the launcher, topmost, `WS_EX_NOACTIVATE \| TRANSPARENT \| TOOLWINDOW`, `WM_NCHITTEST` → transparent; one thumbnail registered at a time (the new one before the old one goes, so a swap doesn't blank), the source cropped to the window's visible frame (`DWMWA_EXTENDED_FRAME_BOUNDS`), the caption from the window's title and process. Cloaked windows (other workspaces) still have their content in DWM. `PreviewWindow.ShowContent`: the same frame with a clipboard entry's view where the thumbnail goes (no thumbnail registered; text, image, a white RTF page through `TextRange.Load`, a note and a footer; the shape from the content). `MainWindow.Preview.cs`: follows `Results.SelectionChanged` with one `DispatcherTimer` (a window row's `Preview` first, else its `ContentPreview` when `preview.clipboard` is on; content is loaded by `Task.Run` and shown only if the row is still selected), hides with the launcher, placed again after `PlaceOn` and on the launcher's `WM_SIZE` (its height follows the results; `SizeChanged` comes before the HWND has resized), and again when `#` opens or closes another window's actions A `PreviewTarget` may carry a `PreviewPicture` (`Picture`; a background tab's screenshot, `TabCaptures.cs`, or a plugin's): `MainWindow.Preview.cs` shows the window while it's fetched off the UI thread, then `PreviewWindow.ShowPicture` (an `Image` in the thumbnail's place; `DecodePicture`: PNG or JPEG, at most `PreviewPicture.MaxSide`). The thumbnail, content and picture modes replace one another. |
| `TabCaptures.cs` | Screenshots of browser tabs for background tabs' previews. `TabCaptures`: by window handle and tab runtime ID, with the title (shown only while it's the same), JPEG bytes and time; `AfterRead` (each tab read: drop pictures of tabs and windows gone, queue every window's front tab unless captured with that title in the last 30 s), `FocusLeft` (GlazeWM's `focus_changed` left a browser window: its front tab read with `BrowserTabReader.TabsOf`, then captured), `Store` (2 h max age, then least recently used beyond 40 pictures or 8 MB), `PictureFor` (a `PreviewPicture` keyed by the capture, whose `Fetch` returns the bytes from memory), `Clear`; private windows never; one below-normal thread of its own. `PrintWindowCapturer`: `PrintWindow(PW_RENDERFULLCONTENT)` into a 32-bit DIB, refused when minimized or blank (`IsBlank`), cropped to `DWMWA_EXTENDED_FRAME_BOUNDS`, scaled to 720 px wide, JPEG quality 80 (`Encode`; about 35 ms and 30 KB for a 1900×1000 window). Wired in `App.Composition.cs` (`preview.enabled` and `tabCaptures`; off clears). The picture display (`PreviewTarget.Picture`, `PreviewWindow.ShowPicture`) is shared with the browser extension's pictures. |
| `TrayIcon.cs` | The notification-area icon: `Shell_NotifyIcon` (`NOTIFYICON_VERSION_4`) on a hidden 0×0 tool window of its own (`HwndSource` "GlazeLauncher tray"), a native popup menu (`TrackPopupMenuEx`), and the icon drawn with WPF at the taskbar's small-icon size (`GetSystemMetricsForDpi` at the taskbar window's DPI) and handed to Windows as a PNG icon (`CreateIconFromResourceEx`). Added again on `TaskbarCreated` (Explorer restarted, or it started before the taskbar) and redrawn on a display or DPI change; the tooltip follows the hotkey (`HotkeyService.StatusChanged`) and says "· presenting" while present mode is on; the menu's Present mode item is checked then. `App.OnTrayCommand` runs the choices |
| `PresentKeys.cs` | Present mode's key catalog (pure, tested). `Chord` (Ctrl / Alt / Shift / Win + a virtual key), keycap label ↔ VK (the inverse of `KeyCatalog.KeyLabel`), `PresentKeys.Parse` (`0–9` ranges give one chord per digit). `PresentCatalog` indexes GlazeWM's rows (`KeyCatalogCache`: normal keys and each binding mode's), the launcher's (`KeyCatalog.LauncherKeys`: global, workspace and inside keys) and `WindowsShortcuts` by chord; `Match` applies the order (the active mode's keys replace GlazeWM's normal ones, as GlazeWM's `active_keybinding_configs` does; then the launcher's global keys, its workspace keys and GlazeWM's keys while connected, the inside keys while the launcher is open, the Windows list) and drops typing (`IsTyping`) and the launcher's editing keys (`IsEditing`). `OutcomeOf` reads what a GlazeWM command is expected to change; `FillDigit` writes the digit into a range's title |
| `PresentInput.cs` | `KeyTracker` (pure, tested): key events → chord presses; drops synthetic keys, modifier-only presses and auto-repeat (a held key's key-down within 1.1 s of its last one; a longer gap means a missed key-up), and modifiers `GetAsyncKeyState` says are up. `InputHooks`: `WH_KEYBOARD_LL` and (for the ripple) `WH_MOUSE_LL` on one thread of their own with a message loop; each hook procedure only `PostThreadMessage`s the event to that thread and returns `CallNextHookEx`, so matching runs after the key has gone on. `Reinstall` puts them in front of hooks installed since (GlazeWM's, after a GlazeWM restart: its hook swallows the keys it binds). Nothing about keys is logged |
| `PresentLines.cs` | `LineQueue` (pure, tested): the lines, newest last, at most `maxLines`; the same entry and keys as the newest line count up; `Notice` lines ("Present mode on"); `IsIdle`. `OutcomeTracker` (pure, tested): after a key with an expected change, the next GlazeWM snapshot within 0.5 s is compared with the one at the key (focused workspace, focused window, where the focused window is); only the newest key's outcome is looked for; app names only |
| `PresentOverlay.cs` | `ClickThroughWindow`: a transparent WPF window (`AllowsTransparency`) made click-through and never activated (`WS_EX_TRANSPARENT \| LAYERED \| TOOLWINDOW \| NOACTIVATE`, `WM_NCHITTEST` → transparent, `WM_MOUSEACTIVATE` → no), placed in physical pixels and raised above other topmost windows with each line. `PresentCard`: one line drawn in `OnRender` (Refined Steel colours, `ChamferBorder.Shape` keycaps with a heavier bottom edge, the newest with the selected-row gradient and accent bar; older ones dim their content). `PresentOverlay`: a band across the monitor's work area (bottom: 24 DIP up, plus 48 when the work area reaches the screen's edge, for an auto-hiding taskbar; top: 44 DIP down, under the bar), the roll (a new card rises 16 DIP in 180 ms, the others slide 220 ms, one past the limit slides out), the ×N pulse and the idle fade (400 ms). `PresentBadge`: the PRESENTING chip. `ClickRipples`: four small reused windows |
| `Displays.cs` | The connected displays (`EnumDisplayMonitors` for bounds, scale and primary; `QueryDisplayConfig` / `DisplayConfigGetDeviceInfo` for each monitor's device path and EDID name), `DisplayInfo.Label`, `Position` (left / middle / right), `Resolve` (`presentMode.display` → a display, or follow focus; a missing one is reported, never guessed from the model) and `RippleShows` |
| `PresentMode.cs` | The controller (`App.StartPresentMode`): `SetOn` / `Toggle` (never saved), starts and stops the hooks, matches on the hook thread (only hits go to the UI thread), places the overlay and the badge on the chosen display (`Displays.Resolve`; listed again 1.2 s after `monitor_*` events or Windows' `DisplaySettingsChanged`) or the monitor you're on (`WorkspaceGroups.TargetMonitor`, or the foreground window's monitor without GlazeWM), the idle timer, GlazeWM's binding modes (`ActiveMode`, not `glazeSignalMode`), connection and config changes (catalog rebuilt off the UI thread), `SnapshotRefreshed` for outcomes, and `MainWindow.ResultRun` for Enter (`SafeName`). The launcher counts as open for 400 ms after it hides, so the Enter or Esc that closed it still matches |
| `WorkspaceManager.cs` | Workspace groups, the monitor you're on, Alt+N / Alt+Shift+N, and syncing workspaces to monitors (see Workspace manager). Writes the config GlazeWM reads (`KeyCatalog.ConfigPath`: `GLAZEWM_CONFIG_PATH` when set); only a reload GlazeWM refuses reverts it, one it doesn't answer keeps the file and the sync retries in 2 s; Ctrl+Alt+R goes ahead when Windows and GlazeWM never agree on the monitor count |
| `GlazeClient.cs` | WebSocket client for GlazeWM IPC `ws://127.0.0.1:6123`: `sub --events …`, `query monitors`, `command [--id X] …`. On any event it re-queries the tree (80 ms debounce), forwards `window_managed`, and raises `EventReceived` and `ConnectionChanged`. `focus_changed` also raises `FocusChanged` with the focused window's handle straight from the event (0 for a workspace), for the focus border. `binding_modes_changed` raises `BindingModesChanged` with the active mode names (no re-query); `App` toggles the launcher when `IsSignal` finds `glazeSignalMode` among them. `WmSnapshot.TargetMonitor` is the monitor a one-digit `@N` refers to. `WmWindow` keeps id, handle, title, process, workspace and focus, not the window state; `WindowStateAsync` queries one window's state on demand |
| `ShellIndex.cs` | Refreshes the app catalog and known folders on the background STA thread. Checks Store package status while indexing apps and re-indexes on open if the index is older than 2 min. Marks each `AppEntry` as packaged, whether it can run as administrator (`CanElevate`) and whether its shortcut passes arguments (`HasArguments`). |
| `AppMatcher.cs` | `AppMatcher`: the best app for a window's IDs when several share them (see "Matching a window to an app"); `TerminalShells`: the shell in a Windows Terminal window's active tab, from its title |
| `KnownFolder.cs` | Resolves the standard per-user folder IDs with `SHGetKnownFolderPath` and publishes the folders Windows can resolve |
| `Search.cs` | Query parsing (`@N`, the loose `*`), `SearchTerms` (the query's words, split once per keystroke), fuzzy match tiers and character positions (`Fuzzy`: words in order, words in any order, words across title and subtitle), merged ranking (provider switches, section sizes, home limits and ranking option from the settings; each section's best few kept, title before subtitle), the available scope chips, shared result model (`MatchedAlias` for the tag, `AliasKey` / `AliasTitle` for the alias actions, which `SearchEngine.ActionsFor` adds; alias rows from `IAliasTargets.AliasResults`, also for a kind kept out of All; `SourceIconPath`/`SourceIcon` for the "app it lives in" badge, which any provider can set and `MainWindow.LoadIcon` loads through `IconCache`), `WindowIdentity` |
| `SearchProviders.cs` | `ISearchProvider` contract and the compiled-in app, window, folder, command and go-to-workspace providers. A `Pinned` result is shown above all ranked results. `SearchContext.AliasHits` holds the query's alias matches (computed once per search); `WithAlias` picks the better of name and alias match. The window provider keys a window's aliases to its app (`app:`) or `win:<process>` |
| `ResultActions.cs` | `ResultAction` (title, glyph, callback, optional shortcut, submenu, flags, Shift variant), `KeyChord`, `ActionContext` (snapshot + resolved `@N`), and `ActionKits`: the shared app, window and workspace-slot action sets providers compose. `ResultConfirmation`: the result list's second Enter (arm, run, cancel, `Carry` through late results) |
| `WindowsActionSearchProvider.cs` | The Windows actions (`WindowsAction` table: title, glyph, other words, confirm title), matching, availability (sleep, hibernate, the Recycle Bin, refreshed on open) and `ActionFor` (Confirm, RestoreFocus, Destructive flags) |
| `SettingsPages.cs` | The Windows Settings pages and classic tools table (`SettingsPage`: titles by build, category, target, keywords, min/max build, System32 file, canonical name, admin, Start menu), category names and glyphs |
| `SettingsCatalog.cs` | Which pages show (`SettingsCatalog.Available`: build, the Settings app's page names, battery, tool files, policies), reading the `ms-settings:` names from the Settings binaries (`ScanPageNames`, `Trusted`), `SettingsPolicy` (NoControlPanel, SettingsPageVisibility, DisallowCpl, RestrictCpl), `WindowsSettingsSystem` (the real reads), `ShellSettingsOpener` (ShellExecute, `runas`, consoles through `mmc.exe`) |
| `SettingsPageSearchProvider.cs` | The `$` provider: the shown pages (environment once, policies on each open), matching by title, other names and keywords (shown in the subtitle), All's limits, actions (Open / Open as administrator, Run as administrator, Copy link / command), alias names |
| `Calculator.cs`, `CalculatorSearchProvider.cs` | The calculator: a recursive-descent evaluator over a span (decimal, double fallback, no allocations but the result), formatting (15 significant digits, grouping, hex, binary, byte units), the All pre-check; the `=` provider (the pinned row, the error row, `ans`, Copy / Paste / Copy expression / hex / binary) |
| `WindowsSession.cs` | `IWindowsSession` (the test seam) and `WindowsSession`: `LockWorkStation`, `SetSuspendState`, `ExitWindowsEx` after enabling `SeShutdownPrivilege` (hybrid when `HiberbootEnabled`), `SHEmptyRecycleBin` on its own STA thread, `SHQueryRecycleBin`, `SC_MONITORPOWER` posted to the launcher's window, Modern Standby from `GetPwrCapabilities` (`AoAc`) |
| `ClipboardHistory.cs` | `ClipboardEntry` (text, image or files; only the first 8 KB of text in memory), `ClipboardCapture`, `ClipboardHistory` (one writer thread fed by a queue: batched transactions, then the limits; the in-memory cache of the newest 2,000 and pinned entries; `Configure` for the switch and `keepAfterRestart`; `Flush` / `Shutdown`; `Older` and `SearchDatabase`: the full-text search on a background task, newest query only, paging within a 40 ms budget, `Changed` when hits arrive; `FullText` for pasting), `DpapiClipboardVault` (reads the older `clipboard.dat` once, through `Dpapi`) |
| `ClipboardStore.cs` | The SQLite store (`clipboard.db`, WAL, incremental auto-vacuum, small columns before the text; schema version 2): upsert by SHA-256 (a repeat gets a new, higher id: id order is recency), a contentless FTS5 trigram index with the id as rowid, a text copy's HTML and RTF in `entry_formats` (by entry id, compressed; a repeat replaces them; the rows' `Rich` flags from its index; version 1 databases get the table added, rows kept), PNG files named by hash, eviction by size (estimated per entry from the database's share per text byte), count and age, clears, merge + incremental vacuum + checkpoint after deletes, a read-only connection for searches; `PrivateAcl` (user, SYSTEM, Administrators; not inherited) |
| `RichText.cs` | `RichFormat`, `StoredFormat`, `RichFormats` and the pure helpers: trimming the NUL padding, the CF_HTML header's offsets (`Fragment`, `Document`), `IsWrapperOnly` (no formatting tags, `style` or styled classes), Brotli compression (quality 5, only when it saves space), the 8 MB limit per format |
| `ClipboardPreview.cs` | `ClipboardPreviewTarget` (a row's `ContentPreview`, equal by entry id, with its loader), `ClipboardPreviewContent` and `ClipboardPreview.Build` (off the UI thread: the first 200 lines / 20,000 characters through `ClipboardHistory.TextHead` with the footer, `LooksLikeCode`, the image decoded through `ClipboardImages.LoadFile`, the first 30 files, a rich entry's RTF up to 512 KB or the HTML note, the shape `TextAspect`) |
| `ClipboardImages.cs` | On the writer thread: the size from a PNG or DIB header without decoding, decoding (`CF_DIB` gets a BMP file header), a hash of the pixels as BGRA (PNG and bitmap copies of a picture hash the same), PNG encoding, the 64 px thumbnail; `Load` for a row's thumbnail |
| `ClipboardListener.cs` | `AddClipboardFormatListener` on the launcher window; `WM_CLIPBOARDUPDATE` only wakes the reader thread, which opens the clipboard (`OpenClipboard(NULL)`, retrying while another program holds it), skips the private formats and `excludedApps`, reads `CF_HDROP` (`DragQueryFile`), else `CF_UNICODETEXT` (with `HTML Format` and `Rich Text Format` up to 8 MB each when `richText` is on), else the `PNG` format or `CF_DIB` as raw bytes, and the owner's program name |
| `ClipboardPaster.cs` | `ClipboardPaster` (set the clipboard, wait for the previous window, Ctrl+V) with the test seams `IClipboardWriter` (text; text with HTML and RTF in one data object, the bytes as read; image: bitmap + `PNG`, files: drop list + `Preferred DropEffect` copy) and `IPasteInput` (`Win32PasteInput`: `SendInput`) |
| `ClipboardSearchProvider.cs` | Clipboard entries as results (the `"` scope): the cache matched at once, then the database's hits for the same query (checked again if they're for an earlier one); matching anywhere (no subsequence), images and files by their search text; the one-line title and snippet, the subtitle, thumbnails (decoded once, a few hundred kept), the Pinned and Rich badges; pinned first then newest for an empty `"`; actions (Paste, Copy only, Pin / Unpin, Delete entry, the clears). `ClipboardCommandProvider`: the three "Clear clipboard history" commands under `>` (Commands), on the same switch |
| `PluginProtocol.cs` | The plugin protocol's data ([`plugins.md`](plugins.md)), parsed and checked without I/O: declarations (searches, types, actions, allowed shortcuts and prefixes, base types and their built-in ids), items (lengths cut, invalid ones dropped one by one, paths and URL schemes checked), window references, manifests |
| `PluginConnection.cs` | JSON-RPC 2.0, one compact message per line, over a pipe or a process's stdin/stdout: a reader task handing messages over in order, requests with timeouts and `$/cancelRequest`, replies, and closing on an over-size line (8 MiB), 10 bad lines a minute, or a write that doesn't get through in 5 s |
| `PluginHost.cs` | The plugin host: the pipe `GlazeLauncher.Plugins` (this user only, network denied, up to 32 connections), `initialize` within 5 s (declaration checked, merged with a manifest for stdio), instances per plugin id, pushed lists applied at most every 100 ms, query and invoke requests (invoke waits 1.5 s; errors become `ActionFailedException`, -32002 hides the item), `preview` requests (3 s, cancellable), the processes whose built-in rows a connected plugin supersedes (`SupersededProcesses`, read by `BrowserTabSearchProvider`), the providers (prefixes by plugin id, settings overrides), switches (`setEnabled`), statuses for Settings and the `plugins` pipe command; the manifest folder (scan, watcher, last good version) and `PluginRunner` (start without a shell in a job object, stderr to the log, idle stop, 3 crashes in 10 min stop it). `JobObject` ends stdio plugins with the launcher |
| `PluginSearchProvider.cs` | One provider per plugin search (`IScopedProvider`: its own scope chip and section; `PluginKinds` gives it a scope and kind number above 1000): pushed items matched by title and keywords (substring or better, below the title), home and own-scope listing in the plugin's order, query mode in the background like file search. `PluginActions` builds an item's actions (plugin actions with `WaitForReply` and `Then`, the base's built-ins through `ActionKits`); `PluginWindows` resolves window references among GlazeWM's windows or all visible ones |
| `Settings.cs` | `LauncherSettings` (with `HomeSettings`, `SearchSettings`, `ProviderSwitches`, `SectionSizes`; the switches and sizes each read one table, `ByKey` / `ByKind`) and `SettingsStore`: load, normalize, watch, atomic save of `settings.json` (the move retried 3×; a save that still fails changes nothing and `Update` returns false). `Changed` always carries `Current`, one event at a time and in order |
| `Hotkey.cs` | `LauncherHotkey` (parse, format and check the hotkey text), `HotkeySpec` (which setting a service owns and its texts: `Launcher` for `hotkey`, always set, Alt+Space as the fallback; `Keys` for `cheatSheetHotkey`, optional) and `HotkeyService` (registers it on the launcher window, retries every 5 s while another program holds it, applies changes from the settings window and hand edits, releases it while the settings window waits for new keys; `TryChange(null)` turns an optional key off; `Conflict` refuses the other service's key) |
| `KeyCatalog.cs` | The cheat sheet's data (from the older launcher's `ShortcutCatalog`): `KeyEntry` (combinations, title, group, source, commands), `KeyCatalog.LoadGlazeConfig` (YamlDotNet over `config.yaml`: `keybindings` then each `binding_modes` entry, groups from the comment above, `Describe` titles, `KeyLabel` keycaps, skips what drives the launcher), `LauncherKeys` (the launcher's keys from its settings; `InLauncher` is the in-launcher key list, kept in step with `MainWindow.HandleKey` by hand) and `KeyCatalogCache` (time + size + signal-mode stamp; parses only when it changed; `Error` for a missing or invalid file) |
| `KeySearchProvider.cs` | The Keys scope (`!`): the list order (global launcher keys, GlazeWM's, in-launcher keys) as a rank for the empty query, matching on title, keys, commands, group and source, a pinned error row, `ActionsFor` (Run with `RestoreFocus`, Copy keys, Copy command; an inert row for launcher keys) and `RunAsync` (each command as written, through `GlazeClient.RunCommand`, stopping at the first refusal). `RefreshAsync` checks the config on each open on a pool thread |
| `KeyboardLayout.cs` | `KeyboardLayoutSwitcher`: switches to the first installed English layout once the launcher has focus (`ActivateKeyboardLayout`; the previous language is read from the launcher's own thread, which now holds the shared language), and on hide restores it per `DecideRestore`: not if the user changed it while open, not in per-window language mode; if focus already moved, posts `WM_INPUTLANGCHANGEREQUEST` to the new foreground window too. `MainWindow` calls `Apply` at Input priority after showing and `Restore` before hiding |
| `OpenWith.cs` | Open with ›: rules for a file, the Enter rule, Windows' handlers (`SHAssocEnumHandlers`, `IAssocHandler`), Choose an app… candidates, `AddRule`; `OpenWith.Shared` is what `ActionKits.File` uses |
| `ExplorerFolders.cs` | `folders.openIn = tab`: `Decide` (pure: an Explorer tab showing the folder, preferring this workspace, then a shown one; else a window for a new tab in that order; else a new window), `OpenAsync` (reads the tabs live, then `Actions.FocusWindow` and `ExplorerTabs.SelectAsync` / `OpenInNewTabAsync`, falling back to the result's own new-window open). `ExplorerFolders.Shared` is what `ActionKits.OpenFolder` reads; in `window` mode the folder actions are the same objects as before |
| `SettingsWindow.xaml(.cs)` | The settings window (see Settings window); one partial file per page (`SettingsWindow.General.cs`, `.Search.cs`, `.Clipboard.cs`, `.OpenWith.cs`, `.Aliases.cs`, `.Index.cs`); check boxes save through `SaveToggle` |
| `IndexClient.Settings.cs` | GlazeIndex settings requests for the File index page (`IndexClient` is `partial`) |
| `Aliases.cs` | `AliasBook`: alias index built lazily from the current settings (no events or locks), exact/prefix matching per query (kinds switched off by `aliasesEverywhere` left out), add (raises `Added`), move, remove and `RemoveTarget` through `SettingsStore.Update`. `IAliasTargets`: what a provider tells about its alias targets (`DescribeAlias`; `AliasResults`, rows for alias hits its search wouldn't return; `AliasAdded`). `AliasKinds`: the key prefixes, their names and which are extended. `AliasTargetComparer`: `path:` keys ignore case and a trailing `\` |
| `BrowserTabSearchProvider.cs` | Browser tab rows from the shared `BrowserTabReader` cache (refreshed when the launcher opens; asks for the address bar when `matchUrls` or `siteIcons` needs it). Titles go through `BrowserProfile.CleanTitle`. Enter selects the tab by its runtime ID within the original browser window. A tab row's icon is the tab glyph and its `SourceIconPath` is the browser's exe (the badge). After each read, background tabs' URLs are guessed on a pool thread (`TabUrls`, `UrlsLoaded`); `Changed` → `MainWindow.RefreshResults` when they differ from the last answer. A guess is shown with `≈` (and ` ?` when ambiguous), matched at −70 (the address bar's at −60), and feeds the page alias key and Copy URL (`ActionKits.Tab`'s `url`). |
| `BrowserTabUrls.cs` | `TabUrls` (background tabs' URLs from History) and `InferredUrl`. `For`: background tabs (not private) grouped by profile (the window's, else every profile), each profile's missing titles looked up in one connection on the shared copy (`SELECT url … WHERE title = $title ORDER BY last_visit_time DESC LIMIT 8`), cached per copy until it's refreshed; `Decide` (pure): http(s) pages only, distinct by `UrlMatch.Normalize`, 1–3 → the newest (`Pages`), 4+ → none; two open tabs with the title → `SharedTitle`. Holds the copies' `ReadGate` while reading. `Key` = window, runtime ID and title. |
| `BrowserTabReader.cs` | The Chrome and Edge tab cache, shared by tab results and favorites, read on a background thread using only the browsers' accessibility chrome: one bounded walk per window finds the tab strip (the profile's class names) and, when a caller or a registered demand (`WantAddress`) asks, the address bar (`ValuePattern`), whose URL belongs to the tab whose cached `IsSelected` is true. A request for the snapshot being read or last read joins that read (each launcher open has a new snapshot), so an open walks each window once. `Select` picks a tab by runtime ID within its window; `TabsOf` and `ReadAddress` read one window now (`IBrowserTabControl`, for the favorites' live check). Each window's profile and private state (`ProfileOf`, `BrowserTab.Profile`): its title and accessible name, else (several profiles, not settled) a bounded walk for the profile button (`…AvatarToolbarButton`); remembered per window handle once settled, forgotten when the window is gone. |
| `BrowserWindowProfile.cs` | `WindowProfile` (profile folder and shown name, private, several profiles; `Label` for rows) and `BrowserWindowProfiles.Identify` (pure): the private words (`InPrivate`, `Incognito`) outside the page's own title segment or on the button; one profile → it; else the last ` - ` segment before or after the browser's brand that names a profile (never the first segment, the page title); else the button's name naming exactly one profile as whole words. Zero-width characters (Edge's `Microsoft​ Edge`) are dropped. The process command line can't tell windows apart (all profiles share one process). |
| `BrowserProfile.cs` | The browser table (from the older launcher): name, process, tab-strip class names, Chromium status-suffix regex, address-bar class, `User Data` folder, exe (`ResolveExecutable`: Windows' App Paths, the user's then the machine's, else the bare name; cached). `All` = Edge, Chrome; `For(process)`. **Another Chromium browser** (Brave, Vivaldi): add an entry to `All` with its process name, `User Data` folder and exe; the Chromium tab-strip classes and suffix regex usually fit (check its tab strip's class with an accessibility inspector); its tabs, site icons and favorites then work. Firefox needs a different reader. |
| `UrlMatch.cs` | `WithoutScheme` (shown and matched), `Normalize` and `SamePage` (scheme, `www.`, fragment, trailing `/` ignored), `IsSameOrUnder` (the page or a page under it: `/team/items` is under `/team`, `/team2` isn't; favorites) |
| `BrowserData.cs` | A browser's `User Data` folder (from the older launcher): `BrowserData.Profiles` / `ProfileDirectories` (profiles in `Local State` with their shown names, re-read when it changes; `Default` otherwise; `BrowserProfileFolder.FromInfo`: a profile on its default name is shown by Edge's `shortcut_name` or the account's given name, and `AllNames` keeps every name for matching window titles) and `DatabaseCopies` (private copies of locked databases in `cache\<browser>-<profile>\`, with `-journal`/`-wal`, at most once a minute and only when changed, made again at once if deleted meanwhile; `DeleteAll`, static `Delete`; `ReadGate`, held by readers sharing one set of copies). Site icons and favorites (their own instance in `cache\favorites\`, shared with tab URLs) use both |
| `BrowserFavorites.cs` | `Favorite` (name, URL, subfolder, browser, profile folder and name; `Key` = `fav:<browser>\|<profile>\|<url>`, for frecency and aliases), `BrowserFavorites` (from the older launcher's `ChromiumFavorites`: `Parse` walks every root of a `Bookmarks` file and keeps bookmarks inside folders with a configured name, at any depth; one per URL; bookmarklets and non-absolute URLs skipped (`IsOpenable`); `Load` reads every profile, re-parsing a file only when it or the folder list changes) and `FavoriteHistory` (the older `ChromiumHistory`: titles per favorite from a copied `History`, `LIKE` on the normalized URL then `IsSameOrUnder`, newest first, 25 each; `Clear`) |
| `FavoriteSearchProvider.cs` | Favorites as results (see Using it). `RefreshAsync` (when the launcher opens): bookmarks on a pool thread, joins the shared tab read with the address bar, asks `SiteIcons` in advance, and loads History titles in the background (`Changed` → `MainWindow.RefreshResults` when they arrive). `Search` matches name, URL (−60) and subfolder (−80) and computes the badge from `FavoriteStatus.Evaluate` (an active tab's URL, else a background tab title from the expected titles: the name plus History's; uncertain when another favorite expects the title too). `Offers` is false without favorites, so the provider doesn't keep the `^` chip alone. `FavoriteLocator`: `BrowserWindows` (this workspace, shown, any), `NewTabTarget` (the nearest window of the favorite's profile, else one of unknown profile, else a new window), `OtherProfile`, `Find` (the live check through `IBrowserTabControl`, skipping other profiles' windows), `Arguments` / `Open` (`--profile-directory`, `--new-window`, quoted; ShellExecute; if the exe can't start, only an http/https page goes to the default browser, never a file or another app's protocol) |
| `SiteIcons.cs` | Favicons for tab rows (the older launcher's `ChromiumIcons`): `Lookup` on the copied `Favicons` with `History` attached (exact URL from `UrlCandidates`, which adds the scheme, `www.` and the root slash Chrome's address bar leaves out; then the title's most recent page; then any page of the same site; the bitmap nearest 32 px), `Decode` to a frozen image. `Cached` / `Request` serve the UI: one background thread of its own (below normal priority), hits kept, misses retried after a minute. Copies in `cache\icons\` (a sibling of the favorites' `cache\favorites\`). `Clear` when the setting turns off. `App.xaml.cs` deletes `cache\` on start, exit and crash replacement (only the resident instance) |
| `MainWindow.xaml.cs` (`LoadIcon`) | `ResultItem.PreferredIcon` (`ResultIcon`: `Cached`, `Request`): a known icon is shown at once (no flicker while typing); otherwise the glyph or `IconPath` icon shows and the preferred one replaces it when found. Browser tab rows use it for site icons |
| `ExplorerTabs.cs` | File Explorer's tabs, ported from the older launcher, all on the shared shell STA worker: `ReadAsync` (Shell.Application lists each tab's folder; `IServiceProvider` → `IShellBrowser` → `IOleWindow` gives the tab's own `ShellTabWindowClass` window, and the window's topmost such child, `Native.FindWindowEx`, is the active tab), `SelectAsync` (the UI Automation tab item with the folder's name or full path, confirmed by the tab's window, so tabs with the same name are told apart), `OpenInNewTabAsync` (the tab strip's `AddButton`, then `Navigate2`; no keystrokes), `ReadFrontAsync` (the window in front: its active tab's folder and `Document.SelectedItems()`, at most 500, each item's path and whether it's a real folder; disk checks only for local paths). `Managed` keeps the tabs of GlazeWM-managed Explorer windows. `PathMatch` compares paths as Explorer reports them |
| `FrontWindow.cs` | The window in front when the launcher opened: `FrontWindowSource.Capture` (from `MainWindow.ShowLauncher`; `Resolve` skips the desktop, taskbars, Start and the launcher's own process behind `IWindowFacts`; reads Explorer's folder and selection in the background and raises `Changed`, a later capture winning), `Item` (the row, `ResultItem.OpensActions`), `FrontWindowSearchProvider` (the `@N` move row and the home row, pinned, All only). `ActionKits.FrontWindow` builds its actions (GlazeWM commands by `--id`, so the window needn't have focus; `Actions.ToggleFloating`, `ToggleFullscreen`, `Minimize`, `SetShownOnTop`, `OpenInVsCode`). `MainWindow.OpenFrontActions` (`#`), `App.MoveSlot` (Alt+Shift+N while open) |
| `ExplorerTabSearchProvider.cs` | Explorer tabs as results: refreshed on open like browser tabs (no COM call without an Explorer window), matched by name then path, actions from `ActionKits.ExplorerTab`; Enter runs `Actions.FocusWindow` (switching workspace) and then selects the tab |
| `ShellLink.cs` | `IShellLinkW` (from the older launcher): `ReadTarget` (the stored path, the saved attributes' directory flag and the icon file, without `Resolve`), `Create` (tests) |
| `ShortcutFolders.cs` | `Shortcut` (name, file, `ShortcutKind`, target, `IsNetwork`, icon path, group, badge; `Key` = `shortcut:<file>`), `IPathProbe` (the only file-system questions about a target; tests record them), `ShortcutFolders` (the older launcher's reader: `Scan`, `Read`, `IsFolderTarget`, `ReadUrl`, `IsNetwork`: UNC or a `GetDriveType` network drive; per-file cache by write time) and `ShortcutFolderIndex` (scans on the shell STA worker, at start, when `indexedFolders` changes and 500 ms after a `FileSystemWatcher` event; `CheckRootsAsync` on each open for folders that appeared; `Changed` → `MainWindow.RefreshResults`) |
| `ShortcutSearchProvider.cs` | Shortcut results (see Using it): match, subtitle, badge, icon (none for network), `BrowsePath` for local folders; `ShortcutActions.For` per kind, reusing `ActionKits.OpenFolder`, `ShellMenu`, `FileExtras` (the file kit after its Enter actions), `ShowInFolder` and `CopyPath`; `Open` (ShellExecute on a pool thread), `OpenInExplorer` (network folders) |
| `Actions.cs` | What actions do: `Run` (records frecency, logs failures), launch, `LaunchOn`, `RunAsAdmin`, `FocusOrCycle`, `MoveWindow`, `CloseWindow`, `EndTask`, `ShowInExplorer`, commands. Open app and window results share a focus path that runs `focus --workspace N` for hidden workspaces, restores a minimized window (Win32 `SW_RESTORE`, then waits up to 600 ms for GlazeWM to stop reporting it as minimized, because focusing it earlier leaves GlazeWM's focus on the previous window), then runs `focus --container-id`. After an `@N` launch, the next matching `window_managed` window (within 15 s) gets `move --workspace N` and uses the same focus path if following. |
| `WindowElevation.cs` | Open another / Restart as administrator on windows (`Actions.Elevation`): `Decide` (which windows get the rows), `OpenAnother`, `Restart` (starts the helper, reports its exit code through `Notify`, shown by `TrayIcon.Notify`), `RestartRequest` (the helper's base64url JSON argument), `RestartHelper.Run` (the elevated side: close, wait, relaunch; `App.OnStartup` runs it for `--restart-elevated` before any instance check), `CommandLine`, and `Win32Elevation` (process queries with limited rights, `TokenElevation`, the command line through `NtQueryInformationProcess`, same-exe children through a Toolhelp snapshot, `WM_CLOSE`, ShellExecute `runas`) behind the `IElevationSystem` / `IRestartSystem` seams |
| `IconCache.cs` | Windows Shell icons (`IShellItemImageFactory`, 48px, alpha kept) loaded on the STA thread. Known folders use `SHGetKnownFolderItem` first, and the cache warms folder icons before app icons at startup. Keeps the 1500 most recently used; a path without an icon is tried again after a minute; network paths (UNC, mapped drives: `NetworkPath.Is`) get no shell icon, so the row shows its glyph. |
| `UsageStore.cs` | Frecency (half-life 10 days), global and per workspace, saved to `usage.json`; scores that faded below 0.01 are left out when saving |
| `MainWindow.xaml(.cs)`, `MainWindow.*.cs` | UI, in partial files: showing, hiding and placement (`MainWindow.xaml.cs`), `.Search` (results, footer, icons), `.Browse`, `.Actions` (and `ActionRow`), `.Input` (keys, moving the selection, `NavigationKeys`), `.Motion`, `.Scopes`, `.Debug` (the pipe's helpers). (the "Refined Steel" palette in `App.xaml`: `#0a111b` surfaces, `#69bbe9` accent; a chamfered window clipped by a polygon window region instead of DWM's rounded corners, re-applied on `WM_SIZE`), keys, placement, the selection motion and the selected row's Enter hint, and the action list (levels, filter, confirm, shortcut lookup). `ActionRow` is one row of the list |
| `SteelControls.cs` | Drawn elements for the look: `ChamferBorder` (cut-corner frame, 1 device-pixel edge), `KeyHints` (`"↵ Open   Ctrl+K actions"` as keycaps; layouts and drawings cached, so a repeated footer costs a lookup), `TrackedText` (letter-spaced uppercase labels) |
| `HighlightedTextBlock.cs` | Renders matching characters as WPF runs and keeps Unicode text elements intact |
| `WindowRescue.cs` | Uncloaks windows a dead GlazeWM left hidden (see below) |
| `HiddenWindows.cs` | Windows their app hid (tray apps), which GlazeWM drops from its tree: `Observe` diffs consecutive snapshots (`GlazeClient.SnapshotRefreshed`, so no polling) and remembers a managed window that left the tree while it still exists, not visible (state `hidden`, empty id; at most 32); reset on a disconnect; `Current()` re-checks them through `IWindowStates` (`Win32WindowStates`: `IsWindow`, `IsWindowVisible`, show with `SW_SHOW` or `SW_RESTORE` if it was minimized). `Actions.ShowHiddenWindow` shows one, waits up to 1 s for GlazeWM's `window_managed` with its handle and focuses it by the new container id (else `ForceForeground`). Used by the app and window providers |
| `IndexClient.cs` | Client for GlazeIndex on `\\.\pipe\GlazeIndex` (`search<TAB>limit<TAB>text`, JSON reply); 150 ms connect timeout, a 3 s limit per request (10 s for settings requests), 15 s back-off when the service is down or doesn't answer; an unexpected reply reads as none |
| `WindowsRecent.cs` | Windows' Recent items: the newest `.lnk` files in the Recent folder resolved with `IShellLinkW` on a background thread, at most every 5 s; existing targets only (targets on the network aren't checked there: `Unchecked`, the provider checks them through `PathExistence`); `Changed` refreshes the home screen. `FileSearchProvider.Recents` shows them under "Recently opened" (`ProviderResult.HomeSection`) |
| `FolderBrowser.cs` | Folder browsing: the current folder and sort, the listing (`children`) and deeper matches (`search` with `in`) from GlazeIndex, fetched in the background with the newest request winning; builds the rows. `MainWindow` owns the keys and the chrome (`OpenFolder`, `BrowseUp`, `CloseBrowse`, `RenderBrowse`) |
| `FileSearchProvider.cs` | Files and folders from GlazeIndex: background query (only the newest in flight), cached reply, `Changed` → `MainWindow.RefreshResults`; recents for the home screen, whose existence comes from `PathExistence` (never a disk check on the UI thread); `ResultItem.FixedTitleMatches` carries the service's highlight; hits inside a shortcut folder are dropped while the shortcuts provider is on (`ShortcutRoots`, `IsInside`) |
| `Native.cs`, `Infrastructure.cs` | Win32 interop; the log (rolls over to `launcher.log.1` past 512 KB); the shared background STA worker, whose `urgent` work (Explorer tab select / new tab / the read at Enter) runs ahead of queued icon loads |
| `PathExistence.cs` | Whether paths exist, from a cache checked in the background (30 s fresh); a network path is checked on a thread of its own, so an unreachable server holds back nothing; `Changed` when something shows differently |
| `ProcessQos.cs` | `FullSpeed`: power throttling off and an inherited idle or below-normal priority class raised, once at the resident instance's start (EcoQoS otherwise slows it while hidden when GlazeWM started it); `Current` reads the state back for `ProcessQosTests` |
| `TypedPath.cs` | Typed path text worked out without touching the disk (`Resolve`: drive, UNC, `~`, `.\`/`..\`, `%VAR%`; the path, the folder to list and the typed name), `LooksLikePath`, `SplitScoped` (`~ words`, `%VAR% words`), `Expand` |
| `PathChildren.cs` | A folder's items for completing typed paths, from a cache filled in the background: GlazeIndex `children` for local folders, else a direct read (network on a thread of its own), at most 2000, 30 s fresh, 32 folders |
| `EnvironmentTable.cs` | Environment variables (process, then the registry's machine, session and user values; `Merge`), refreshed in the background on each open; `EnvSecrets` (the secret rule); `ShellFolders` (the well-known folders without a variable) |
| `PathSearchProvider.cs` | `PathRows` (a typed path's rows: the path, completions, "Looking…" / "Not found", a server row, the folder search; the browse filter's rows), `PathSearchProvider` (All and `?`), `EnvSearchProvider` (the `%` scope: name match, values only when no name matches, masked secrets) and `EnvActions` |

- **Matching a window to an app.** An app's IDs are its AppsFolder ID (an AUMID or a path), its exe name, its name with spaces removed, and for packaged apps the family name plus a small alias table (`PackagedProcessAliases`: Terminal, Notepad, Calculator, Paint, PowerShell → `pwsh`). A window's IDs are its process name, its process's packaged AUMID (`GetApplicationUserModelId`), and its window AUMID (`PKEY_AppUserModel_ID`). They match if the two sets share any ID. Squirrel apps (Discord) point at `Update.exe`, which is ignored; the name match covers them. When several apps share a window's IDs (many Start shortcuts start `powershell.exe` or `cmd.exe`: Developer PowerShell, Visual Studio's Debuggable Package Manager, the "… Command Prompt" tool shells), `AppMatcher` picks one: the app whose ID is the window's AUMID, then the one whose target is the window's exe path, a shortcut without arguments (`AppEntry.HasArguments`, from `System.Link.Arguments` at indexing) before one with, an exe-name match before a name or family match, and on a tie the first by name. Candidates come from an ID → apps index built once per app list. A classic console window already reports its shell (Windows answers `GetWindowThreadProcessId` with the console's client, so GlazeWM says `powershell`). A window of **Windows Terminal** (the default terminal on Windows 11, one process for all its windows) belongs to Terminal; it also counts for the shell in its active tab when the title names it (`TerminalShells`: an exe path, the console's first title, or "Windows PowerShell" / "Command Prompt" / "PowerShell", with or without "Administrator: "). A tab whose shell set another title counts only for Terminal. The app result's ● and a pending `@N` launch use this; window aliases use the primary app only.
- **Adding a provider.** Register it in `App.xaml.cs`. Search reads a cached snapshot and returns `ProviderResult` entries with a stable ID, match, optional hosting `WmWindow`, display fields, and an `Actions` function. That function is only called for the selected result (footer, Enter, a shortcut, the list), so a search allocates no actions; reuse `ActionKits` where it fits and `ActionKits.Single` for one action. The engine ranks results centrally and the UI renders the supplied icon, text and key hints. Providers with `IRefreshableSearchProvider` update their cache asynchronously when the launcher opens. The browser provider uses the hosting window for workspace ranking and `Actions.FocusWindow` before selecting the tab. The tab cache holds titles and runtime IDs in memory, and frecency stores one key per browser.
- **Launching** uses ShellExecute on `shell:AppsFolder\<id>`, which works for Win32 and Store apps alike.
- **Rescuing windows after GlazeWM dies** (`WindowRescue.cs`). GlazeWM hides the windows of workspaces that aren't
  displayed by shell-cloaking them (`IApplicationView::SetCloak(1, 2)`). When GlazeWM dies, its watcher shows them and puts
  them back on the taskbar but never uncloaks them, and a new GlazeWM skips cloaked windows. They end up on the taskbar
  but invisible, in no workspace and missing from the launcher (seen 2026-11-28 with ChatGPT, Notepad, Signal, Steam and
  Task Manager after GlazeWM died at 22:51 the night before). The launcher keeps the handles from GlazeWM's last snapshot
  when the IPC connection drops. It uncloaks them (`SetCloak(1, 0)`, the same undocumented shell call GlazeWM uses):
  - 3 s after the drop, if no `glazewm` process is running (a dropped connection to a live GlazeWM is left alone);
  - when a GlazeWM connects whose tree doesn't include them; it then adopts them like newly opened windows.

  It only touches windows that still exist, are cloaked by the shell (`DWMWA_CLOAKED` = 2), and are on the current virtual
  desktop (`IVirtualDesktopManager`; windows on other desktops are shell-cloaked too). The handles are in memory only, so a
  launcher restart while GlazeWM is down forgets them. The log line is `uncloaked N window(s) GlazeWM left hidden (…)`.
- **Detached relaunch:** started without `--detached`, the exe relaunches itself through ShellExecute (no handle inheritance) and exits. That's the same protection the Zebar collector has against keeping a parent's sockets alive.
- **Full speed:** the resident instance turns Windows' power throttling off at start (`ProcessQos.cs`): started by GlazeWM it would otherwise count as part of GlazeWM and run under EcoQoS while hidden.
- **Supervisor** (`supervisor/main.rs`, Rust, `GlazeSupervisor.exe`, about 180 KB and 1 MB private memory). GlazeWM starts
  it instead of the launcher. It relaunches itself without inherited handles, keeps one instance (mutex
  `Local\GlazeLauncher.Supervisor`), and starts `GlazeLauncher.exe --detached --supervised` from its own folder, then waits
  on the process handle:
  - exit code 0 (Quit, or `--quit` before a deploy): the supervisor exits too;
  - exit code 3 (`App.ExitAnotherInstance`): its start found a launcher it didn't start running (GlazeWM's `--ensure`
    during a restart wait). The supervised start forwards nothing (no toggle); the supervisor asks that launcher to quit
    (ends it after 5 s) and starts a supervised one; three in a row and it waits 60 s;
  - any other exit (crash, killed): restart at once; repeats within 2 min wait 2 s, 10 s, then 60 s;
  - every 2 s, `IsHungAppWindow` on the launcher's top-level windows (Windows' "not responding": no message processing
    for 5 s); three hung checks in a row end the process (exit code `0xDEAD`) and it restarts. A hang is caught about
    11 s after it starts.
  - A launcher already running when the supervisor starts is asked to quit over the pipe (ended after 5 s if it doesn't) and
    replaced by a supervised one.
  - The hotkeys stay in the launcher (decided 2026-11-27: the supervisor doesn't own them, so key presses never pass
    through it and Windows' foreground rules are unaffected). A key pressed during the few seconds of a hang is lost.
  - Log: `%LOCALAPPDATA%\GlazeLauncher\supervisor.log` (removed at start when over 256 KB).
- **Crash recovery inside the launcher** (`InstallCrashHandling` in `App.xaml.cs`). Under the supervisor (`--supervised`)
  the launcher only logs and exits; it starts no replacement and doesn't register Windows' restart, because a second
  restarter would race the supervisor. Without the supervisor (started by hand) it recovers on its own as follows:
  - An error on the UI thread is logged and skipped. Five within 10 s means the UI is stuck failing, so the launcher starts a
    replacement and exits.
  - An error on a background thread ends the process (.NET can't stop that); the handler logs it and starts a replacement first.
  - The replacement runs with `--detached --restart`: it waits up to 10 s for the old instance's mutex instead of sending it
    "toggle", and exits quietly if another instance keeps it.
  - No replacement if the launcher failed within 60 s of starting, so a broken build can't restart in a loop.
  - `RegisterApplicationRestart("--detached --restart")` asks Windows to restart it after native crashes and hangs as well.
    **Windows Error Reporting is disabled on this PC** (`HKLM\…\Windows Error Reporting\Disabled = 1`), so that layer does
    nothing here; it helps on PCs where it's on. The `--restart` rule keeps the two from ending up with two copies.
  - Doesn't cover native crashes, hangs or being killed on this PC; the supervisor does.
- **Command line:** `GlazeLauncher.exe --toggle|--show|--hide|--keys|--present|--reindex|--sync|--settings|--quit` forwards the command to the running instance over the pipe (`--present` turns present mode on or off). With no argument a second start toggles.
  `--ensure` (for the GlazeWM keybinding) starts and opens the launcher when it isn't running, and does nothing when it is.
- **Debug pipe commands** (send them with a `NamedPipeClientStream` to `GlazeLauncher` opened with `PipeDirection.Out`,
  since the server is in-only and `InOut` gets "access denied"; not available as exe flags): `query:<text>` types a query,
  `enter`, `enter:ctrl` or `enter:shift` runs what Enter would (nothing while hidden), `actions` opens the
  action list (Ctrl+K), `back` goes back a level, `key:<chord>` presses a key through the normal key handling (`key:ctrl+shift+3`,
  `key:ctrl+w`, `key:right`, `key:escape`; while the list is open, `query:` sets its filter), and `snapshot` renders the window to `%LOCALAPPDATA%\GlazeLauncher\snapshot.png` (the cut corners are transparent). `settings` opens the settings window,
  `settings:openwith|aliases|index` opens it on a page, and `snapshot:settings` renders it to `settings-snapshot.png`.
  The pipe lower-cases every line, so a typed path arrives in lower case. The settings window is a normal window, so UI
  Automation from the agent's shell can press its buttons (`InvokePattern`), which is how Remove was tested.
  `ws:focus:N` and `ws:move:N` run the Alt+N and Alt+Shift+N actions (they use the current foreground window, so make
  sure the right window is in front). For crash-recovery tests: `debug:throw` raises an error on the UI thread, and `debug:crash` crashes a background thread
  (the launcher really ends; a replacement starts only after the first 60 s). `debug:hang` blocks the UI thread for 30 s,
  to test the supervisor's hang detection. `debug:rescue:<hex handle>[,…]` runs the window rescue on those handles.
  Present mode: `present:on`, `present:off`, `present:key:<chord>` (`present:key:alt+h`: the chord through the same
  matching as a real key, because synthetic keys are dropped) and `present:click:<x>,<y>` (a click ripple at a screen pixel).
- **Rendering is software-only** (`RenderMode.SoftwareOnly`), and concurrent GC is off. GPU rendering loaded the NVIDIA driver into the process: about 113 → 77 MB private memory after a search. Working set is about 170 MB, mostly shared WPF DLL pages.
- **Without GlazeWM** the launcher still starts and searches apps (noticed 2026-11-27, not designed for). What works and what should happen in that mode is in the backlog.
- **Search speed** (`SearchPerfTests`, Release build, 2026-12-07, on a busy work PC): over 5,000 favorites, 500 tabs, 300
  apps and 100 clipboard entries, a keystroke in All takes about **0.7 ms** (median; p95 about 7 ms, the one-letter
  keystrokes with thousands of matches) and **2 ms with `*`** (p95 about 16 ms). How: the query is split into words
  once per keystroke (`SearchTerms`, on `SearchContext.Terms`); `Fuzzy` matches case-insensitively on the text without
  copying it; subtitles skip the letter-by-letter tier in All (it would be hidden); the cross-field check builds its
  subtitle only for a loose query of several words; the engine keeps each section's best few instead of sorting every
  match; the workspace frecency lookup builds its key on the stack.
- **Clipboard history speed** (`ClipboardPerfTests` with `GLAZE_CLIPBOARD_BENCH=full`, Release build, 2026-12-07, on a
  busy work PC): 100,000 texts (57.7 M characters: 84 % short, 15 % up to 3,000 characters, 1 % 5,000–50,000) and 2,000
  images make a 233 MB history. **Startup** (open, load the newest 2,000): 26–31 ms cold, 20 ms warm. **Adding** a text
  (until written): p50 0.26 ms, p95 1.8–2.1 ms; a 1920×1080 PNG 14–16 ms on the writer thread. **A keystroke** in `"`
  (the in-memory part, on the UI thread): p50 1.9 ms, p95 6 ms. The **full-text index** part (a background task; its hits
  show when they arrive): p50 6 ms, p95 75 ms, max about 115 ms, the slow ones being several words whose matches lie deep
  in long texts. Normal test runs use 10,000 texts and 200 images. Design: the cache keeps typing instant whatever the
  history's size; small columns before the text (counting and listing never read long text); the index counts by
  `(kind, bytes)`; the images folder's access list is set only when it's created (setting it walks every file: 260 ms
  with 2,000 images). Tried and dropped: an index without positions (`detail=none`, half the size, 112 MB) returned so
  many false candidates for several words that weeding them out made the slow keystrokes slower (p95 96 ms).

## Build and deploy

```powershell
cd launcher        # from the repository root
dotnet publish -c Release -r win-x64 --self-contained false -o publish   # ReadyToRun, framework-dependent
cd ..\supervisor
cargo build --release --offline                                          # only if supervisor/ changed
cd ..\browser-host
cargo build --release --offline                                          # only if browser-host/ changed
& $env:USERPROFILE\.glzr\launcher\GlazeLauncher.exe --quit                # exit code 0: the supervisor exits too
Copy-Item ..\launcher\publish\* $env:USERPROFILE\.glzr\launcher -Force
Copy-Item ..\supervisor\target\release\GlazeSupervisor.exe $env:USERPROFILE\.glzr\launcher -Force   # only if it changed
Copy-Item target\release\GlazeBrowserHost.exe $env:USERPROFILE\.glzr\launcher -Force            # the launcher copies it on at start
```

Back up the installed folder first as `.glzr\launcher\before-<change>-<timestamp>\`. Then start the **supervisor** again
(it starts the launcher). From an agent's shell, have GlazeWM start it, so it runs outside the Claude app's package:
send `command shell-exec %USERPROFILE%/.glzr/launcher/GlazeSupervisor.exe` over GlazeWM IPC. Don't use `Stop-Process`
on the launcher to deploy: a non-zero exit makes the supervisor restart it straight away, with the exe still locked.

For the air-gapped bundle, the x64 launcher publishes with `--self-contained true`. The 2026-12-05
local-cache publish produced a 191 MiB folder with .NET and WPF 10.0.15 and native SQLite. Ship the whole publish
folder. GlazeSupervisor still needs the Visual C++ v14 runtime. See the [installer backlog](backlog.md#portability-other-screens-and-a-new-pc).
The project compiles against the Windows 10 build 19041 API surface and declares build 17763 (1809) as its minimum.
The offline installer targets that same minimum. Test the complete bundle on Windows 10 1809 and Windows 11.

**Testing gotcha (agents):** the Claude desktop app is an MSIX package. Processes started from its shell
run inside that package, so their writes to `%LOCALAPPDATA%` are redirected to
`%LOCALAPPDATA%\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\…`, and reads from that shell see the
redirected copy. A launcher you start from the shell therefore logs to a different `launcher.log`
than the real instance GlazeWM starts. Check the real instance with read-only window checks or ask the user. The computer-use
screenshot tool can't target the popup (it has no taskbar or Start entry); use the `snapshot` pipe command instead.

## Tests

`launcher.Tests/` (xUnit, same target framework as the launcher; it references `launcher/GlazeLauncher.csproj`, whose
internals are visible to it). From the repository root:

```powershell
dotnet test launcher.Tests
```

They pin today's behaviour so a change can't break it unnoticed, and run in about a second. Every test runs on in-memory
data: no GlazeWM, GlazeIndex or shell. A module initializer points the launcher's data folder (`Paths.UseDataDir`) at
`%TEMP%\GlazeLauncher.TestRuns\run-<process id>`, its own per test run (emptied at start and exit; folders of runs whose
process is gone are deleted at start), so tests never write the real `launcher.log`, `usage.json` or
`settings.json`, and test runs from several checkouts at once don't delete each other's files. Tests run one at a time, because `WorkspaceGroups.LeftToRight`, `OpenWith.Shared`, `ExplorerFolders.Shared` and `Log.MaxBytes` are static. One test (`HotkeyTests`, the swap) registers real keys: Ctrl+Alt+Shift+F23 and F24, which no ordinary keyboard has, released at the end.

| File | Covers |
|---|---|
| `FuzzyTests.cs` | Match tiers (exact, prefix or whole word, word start, words in order, initials, substring, words in any order, subsequence), the user's examples (`tfs base`, `tfs repos`, `*base tfs`), camelCase and acronym word starts, words split between title and subtitle (loose only), score order within a tier, highlight positions (each word; ascending for loose matches) |
| `QueryAndScopeTests.cs` | `@N` parsing, the loose `*` (`*base tfs`, `* base tfs`, with `@N`; `*.zip` isn't loose), making a query loose (`Query.WithLoose`, after `@N`), the placeholders that mention `*`, the scope prefixes `.` `<` `^` `?` `>` `!` (and that `@`, `=`, `*` … aren't; plugins can't take `*`), which kinds each scope shows (favorites in All and `^`, shortcuts in All and `?`, keys in All and `!`) |
| `SearchPerfTests.cs` | Time per keystroke in All over 5,000 favorites (name, URL, folder), 500 tabs, 300 apps and 100 clipboard entries with some frecency, every keystroke of typical 1–3 word queries with and without `*`; prints the median and p95 (see How it works › Search speed); a generous bound so a busy machine doesn't fail it |
| `ExplorerTabTests.cs` | Explorer tabs on in-memory tabs: `PathMatch` (ported from the older launcher), only GlazeWM-managed Explorer windows, tab strip names (folder name or full path), matching by name and by path, same-named tabs, home / scope / `@N`, loose matches only in a scope, network and `::` folders, actions and glance; in the engine: own section after Browser tabs, `^` and `<`, the switch (not refreshed when off, keeps the Tabs chip) and size 0; setting defaults and clamping |
| `ExplorerFolderTests.cs` | `folders.openIn`: where a folder opens (a tab showing it on any workspace, this one first; a new tab's window on this workspace, a shown one, then any; no folder window → new window), the folder and known-folder actions in both modes (no Shift variant in `window`; Shift+↵ Open in new window in `tab`, the other keys unchanged), the footer's Shift hint, the setting's default, normalization and unknown keys |
| `RankingTests.cs` | `SearchEngine`: tier, then title before subtitle, then open windows (other workspace, then this one), then score (match + provider priority + frecency), title, ID; top hit and section order and sizes, "Show all" rows; loose matches flooding one section don't bury another's strong match, `*` adds 2 rows (not to a size-0 section); the "Try *…" suggestion's threshold (0–2 weak results for 2+ words, not 3, not a words-in-order match, not one word, not loose), always last; one-scope lists (400 cap, empty query lists all); home screen (Recent 6, provider sections 4, Open windows 40); pinned rows; highlights; alias vs name of the same tier |
| `ProviderTests.cs` | The command list, the go-to-workspace row, the app provider (an app named after the typed exe wins, open-window badge; a console window goes to the plain shortcut of its exe, not Developer PowerShell or a tool shell; a Terminal window counts for Terminal and the shell its title names; terminal titles), windows by title or process, known folders, a browser tab row (tab glyph, browser as the badge) |
| `BrowserTabTests.cs` | Browser tabs v2: status-suffix cleanup (ported from the older launcher, synthetic titles), the browser table (`For`, distinct process and data folder, tab-strip classes), `UrlMatch`; the provider on in-memory tabs: the active tab's URL subtitle, URL matching with and without the scheme and its highlight, background tabs title-only, title beats URL, loose URL matches only in a scope (also with `*`), several words in All and in `^` (`tfs base`, `tfs repos`, `*base tfs`, `* base tfs`, `*tfs bse`; reversed words need `*`), words split between title and URL with `*` and their highlights, `matchUrls` off = rows as before, IDs, scope and action unchanged; the setting's default, `null` and unknown keys; the shared `BrowserTabReader` (a snapshot read once, again only for the address bar, a registered address demand); a browser process whose extension is connected (superseded) has no built-in rows |
| `FavoriteTests.cs` | Browser favorites, on generated `Local State`, `Bookmarks` and `History` files in temp folders (synthetic pages). Ported from the older launcher: `IsSameOrUnder`, bookmarks in named folders with subfolders, several folders at any depth, profiles from `Local State` (with names) and re-reading a changed file, History titles (pages under, not `/team2`, other hosts, empty titles; from a copy, deleted by `Clear`), no History, the open status (certain, an active tab elsewhere isn't a title match, shared titles uncertain, closed, other browser), the window for a new tab. New: the live check with a fake `IBrowserTabControl` (address bar first, background candidates in turn, original tab restored, an address bar that never follows), command-line arguments and quoting, `IsOpenable`, only web pages for the default-browser fallback; the provider (subtitle, profile names, matching by name / address / subfolder and highlights, home / `@N` / `^`, badges, History titles, `detectOpen` off, site icons gated, actions and Enter glance, aliases, `RefreshAsync` joining the tab read, nothing read without folders); the engine (section after Browser tabs, `^` only, switch off not refreshed, sizes, **no bookmark folders = results and chips as before**); settings (defaults, cleanup, `null`/`[]`, clamping, unknown keys) |
| `BrowserWindowProfileTests.cs` | A window's profile from its title (Edge's and Chrome's forms, zero-width characters, a page title or unknown name never taken for a profile), the accessible name and the profile button (whole words, one profile only), one profile, private windows (and a page about them that isn't one), Local State's shown names (`shortcut_name`, a renamed profile, the account's given name). Favorites (`FavoriteTests.cs`): `NewTabTarget`, another profile's tab not counted, the live check skipping other profiles' windows, `home.favorites` (a used favorite in Recent, off by default); tab rows naming the profile (`BrowserTabTests.cs`) |
| `TabUrlTests.cs` | Background tabs' URLs from History on generated profiles: the rule (one page, 2–3 ambiguous, 4+ none, browser pages ignored, http/https/www counted once), the window's profile or every profile, private windows, active tabs with a URL and unknown titles left out, two open tabs sharing a title; tab rows (`≈` subtitle, ` ?`, URL match and highlight, ranking below the address bar's URL, alias key, Copy URL, a page alias finding the background tab, the setting off and `matchUrls` off), and `RefreshAsync` loading in the background with `Changed` once |
| `TabCaptureTests.cs` | Tab screenshots with a fake capturer and clock: every window's front tab captured after a read and shown for it once it's a background tab (caption title and source, bytes and time from `Fetch`), none in front, for another tab or a changed title; private windows never; no recapture within 30 s, expiry after 2 h; pictures of closed tabs and windows dropped; the 40-picture and 8 MB caps dropping the least recently used; off and `Clear`; leaving a browser window; a background tab row's `PreviewTarget` with the picture and the window meanwhile; the encoder's crop and scale, and blank pictures refused |
| `SiteIconTests.cs` | Site icons on small generated `Favicons`/`History` databases (synthetic pages) in the temp data folder, ported from the older launcher: a title finds the most recent page's 32 px icon, exact URL beats title, same-site fallback, unknown pages, missing profile or folder, corrupt image data; new: scheme-less address-bar URLs (`UrlCandidates`), every `Local State` profile, an unreadable `Local State`, copies in `cache\` and refreshed only after a minute, `DeleteAll`/`Delete`, background `Request` / `Cached`, `Clear`; the provider sets `PreferredIcon` only with `siteIcons` on (and with `matchUrls` off the row is otherwise as before); the setting. The provider gets its own browser table, so no test reads real browser data |
| `ShortcutFolderTests.cs` | Shortcut folders on synthetic temp folders (`.lnk` files made with `IShellLink`, or for network targets written byte by byte from a simple ID list, because making them through the shell looks the server up; `.url` files written as text; generic `\\server\share` names). Ported from the older launcher's `PlacesTests`: a scan (folder, file and web links, plain files, `desktop.ini` and hidden files skipped, subfolder groups), missing and network roots skipped, `IsFolderTarget`, a link to a share is a network folder, changed links re-read. New: a recording `IPathProbe` proves no UNC or mapped-network-drive path is ever checked (and the network read stays under 2 s; a server lookup took about 5 s), mapped drives count as network, network icon files, badges, the watcher, a setting change and a folder created later; the provider (subtitles, badge, icon and browsing only when local, name / target / group matching and highlights, home / `@N` / `?`, loose matches only in `?`, `Offers`); actions per kind (local and network folders, `folders.openIn = tab`, program and network file shortcuts, web links, plain files, shell items); the engine (section after Apps, `?` only, switch and size, an alias, **no indexed folders = results and chips as before**); index hits inside the folders; settings (defaults, cleanup, unknown keys) |
| `AliasTests.cs` | Exact/prefix matching, normalization, Validate, add/move/remove through `settings.json`, an alias as a result's tag; every kind: `path:` keys ignoring case and a trailing `\`, `aliasesEverywhere` off (no match, kept), `RemoveTarget`, `ActionsFor` adding the alias actions by `AliasKey` and setting, a kind kept out of All found by its alias (and `AliasAdded`), one row when Search and the alias rows both return it, file aliases while the file exists (background check), an Explorer tab sharing its folder's alias, a window by its process, a page alias finding its open tab or a row that opens it. Also `ClipboardHistoryTests` (an alias pins its entry, finds it in All, goes with it) and `KeyCatalogTests` (a key found in All by its alias) |
| `WorkspaceGroupsTests.cs` | `Assign` (primaryFirst, leftToRight, columns, 6 groups), `GroupOf`, `TryParse` with slot 0, `ResolveWorkspace`, labels |
| `LauncherFitTests.cs` | Fitting the window to a monitor: 1080p at 100 % unchanged, a 150 % laptop gets 640×520 DIP, `windowWidth` as the maximum, a taskbar at the top or bottom, staying inside the work area on several screens (also left of the primary), a missing work area |
| `WindowPreviewTests.cs` | The window preview: which window each result previews (a window; a browser tab in front or in the background with its note; a running app's window Enter focuses with "1 of 2", a single-window app, an app not running; plugin items resolved or by `hwnd`, a plugin item with a picture (its window meanwhile, the live window alone when in front, only the picture without a window), pictures equal until a new `capturedAt`, the caption's age; folders and commands none); placement (right at the set width, top-aligned; narrower on a 150 % screen; left; below, centred; nothing fits; a forced side never moves; a tall window keeping its shape on a short screen; unknown size; a second monitor); the follow delays (first, swap, hide, same window); `preview` settings defaults and cleaning |
| `SelectionTests.cs` | Enter runs the row shown: a title starting with the query beats an open window elsewhere on a tie (the `app-notes` / `my-app-notes` case, also as top hit), without a prefix match the old order, a better tier still wins; the selection hold (new query, moved row, first row within and after 300 ms); a deactivation while still in front doesn't hide |
| `ChipScrollTests.cs` | The chip row's scrolling: a row that fits stays at 0, a chip in view doesn't move it, chips past either edge come in with the fade margin, the first and last chips go to the ends, a chip wider than the room shows its start, hints only on a hidden side, wheel steps clamped |
| `ActionTests.cs` | Action lists of apps, windows, files and folders and their shortcuts: Ctrl+Enter, Ctrl+1–9 and Ctrl+0 = workspace N (+Shift stay), Ctrl+Shift+Enter, Ctrl+W, End task only from the list, `KeyChord`; Ctrl+J / N / P (`NavigationKeys.Step`: Ctrl alone, off = nothing), no action using them, `navigation.emacsKeys` default and unknown keys |
| `FrontWindowTests.cs` | The window in front: which windows count (desktop, taskbar, the launcher itself, gone), the Explorer read arriving later and a later capture winning; its actions with a fake GlazeWM (the commands by `--id`: move, `toggle-floating --centered`, `toggle-fullscreen`, `set-minimized`, `set-floating --shown-on-top=true/false` and `shownOnTop` parsed from the tree), an unmanaged window and GlazeWM offline, Move to monitor ›, Explorer selection and folder rows (one program, VS Code found or not, This PC, a share, a selection over the cap); the `@N` row (already there, with text, switched off), the home row (off by default, pinned, `OpensActions`, All only), `#` refused to plugins and in the home footer; Alt+Shift+N with a given window |
| `WindowElevationTests.cs` | Open another / Restart as administrator with the Win32 side faked (no UAC, nothing started or closed): which windows get the rows (elevated, own, explorer, UWP, unreadable, unknown elevation, packaged desktop app through AppsFolder, no visible window), the confirm text and window count, the switch off leaving the list as before, Ctrl+Shift+Enter unchanged, the subtitle cache; Open another's start and a declined or failed prompt; Restart's helper request (process and children, arguments, timeout), a declined prompt closing nothing, the notifications; the helper's order (close, wait for all, start), an app that doesn't close or a lingering child (no relaunch), an app already gone, a failed start and a bad request; the request round trip; cutting the program off a command line |
| `FocusBorderTests.cs` | The focus border: the ring and its hole, cut at the monitor edge, negative coordinates, none for fullscreen, maximized or empty windows; the width at 100/125/150 %; the four strips and their sources, a strip off the monitor hidden, the radius capped at half the window; painting: square corners solid, rounded corners empty outside the curve, opaque on the edge, empty in the hole, partly covered on the curve (anti-aliased) and mirrored left to right, a see-through colour premultiplied; the radius at 150 %; `auto` on only before build 22000; colours as ARGB both ways (`#rrggbb`, `#rrggbbaa`) and the settings → GlazeWM → default order; the settings defaults and hand-edit cleanup; the handle from GlazeWM's `focus_changed` event; GlazeWM's border colour from its config (missing key, broken YAML, missing file) |
| `TrayIconTests.cs` | The tray icon's drawing: a PNG of the requested size (16, 20, 24, 32 px) with transparent cut corners and an opaque middle, and Windows accepting it as an icon |
| `PresentModeTests.cs` | Present mode on a fake GlazeWM catalog with the launcher's real keys: a GlazeWM key with its other keys and expected change, GlazeWM and workspace keys only while connected, a binding mode's keys replacing GlazeWM's normal ones (an unknown mode too), inside keys only while the launcher is open, the Windows list switch, digit ranges, label ↔ VK; privacy: typing, Shift+letters, unknown chords and the editing keys show nothing, a mode's letters only while it's on, and the source has no key logging; `KeyTracker` (modifiers, auto-repeat, a missed key-up, synthetic keys, a stale modifier, the tick count wrapping); `LineQueue` (×N, another key of the same entry, the roll, idle and clear, notices); `OutcomeTracker` (workspace, focus (app name, never the title), move, late and older lines ignored, launcher runs); `SafeName`; the launcher's 400 ms grace (none before it ever showed); `ActiveMode`; `OutcomeOf`; displays (follow focus, primary, by device path, a missing one and an unplugged twin fall back to focus, labels and positions, ripples only on the chosen display); the idle options (`keepUntilNextKey`, a lone notice still fades, kept lines still roll out); settings cleanup (`idleSeconds` up to 60, `display`) and no saved on/off |
| `HotkeyTests.cs` | Hotkey text: canonical form, what's refused (no modifier, Shift only, workspace keys), `RegisterHotKey` flags; the default registers as Alt+Space always did; the Keys hotkey off by default (nothing registered), the two keys can't be the same, Clear only for the optional key (and it empties an unusable value), the specs' settings; a hand edit swapping the two keys (the one test that registers real keys, Ctrl+Alt+Shift+F23/F24), and still no duplicate |
| `SearchOptionsTests.cs` | The General and Search settings: defaults, clamping, unknown nested keys; the engine with a default settings file equals no settings; providers off (not searched, not refreshed), size 0, custom sizes and home limits, `openWindowsFirst` off, which scope chips stay, the home footer legend; each provider's refresh reported alone (a slow or failing one holds back nothing); every switch and section size has its own table row, every size clamped; the section order (cleaned on load, the default not written, missing sections back in their default place, new plugin searches last, a saved order moving built-in and plugin sections but not the top hit) |
| `SettingsTests.cs` | Defaults, defaults written when missing, comments and nulls, `workspaceOrder`, unknown keys kept, broken JSON, Open with rule cleanup and `NormalizeExtension`; a save that fails changes nothing (and is retried first), `Changed` always carries the current settings in order |
| `PathAndEnvTests.cs` | Typed paths (`TypedPath.Resolve` for drives, `/`, `~`, `%VAR%`, `.\` from a base or the profile, `..\`, UNC, a lone `%`; servers and shares never listed; non-paths, unknown and secret variables; `SplitScoped`); the secret rule (secrets and ordinary names); the table (`Merge`: registry over process, `Path` joined, sources; `ValueForPath` refuses secrets; the well-known folders on this PC); the `%` scope (`%user`, `%appd`, `%temp`, `%prog`, a closing `%` on top with its highlight, a secret masked, never matched by value or expanded, its copy confirmed and its value in no action; folder and text values' actions; listing, value and folder matches; kept out of All at size 0); typed paths in the engine (completion order and highlights, a trailing `\` and hidden items, an existing path as the top hit in All, "Not found", the switch and scopes, a network folder listed off the caller's thread with → completing, a server row read from nothing, relative paths from Explorer and from the browsed folder, `appdata%\Co` in `%`) |
| `CalculatorTests.cs` | The calculator: a table of about 100 expressions (precedence, `^` right to left, unary minus, `%` as remainder and percent, `of`, implicit multiplication, separators inside and outside function arguments, `_`, scientific notation, hex and binary, functions, degrees, exact decimals, the double fallback for big and tiny numbers); about 40 errors as messages (division by zero, incomplete, missing operator, unknown name, bad separators, too big, not real, `ans` unset, bad targets, argument counts) and the length and nesting limits; conversions (hex, bin, dec, byte units, auto unit) with title and copy text; grouping, hex and binary forms; the normalized subtitle; `ans`; what counts as math and the All pre-check (dates, paths, words); no allocations while typing; the provider (the row and subtitle, the inert error row, pinned in All only for math, Enter / Ctrl+Enter / copy expression, hex and binary, `ans` and the empty `=`); the engine (no "Try *…" row, size 0, switch off hides the chip) |
| `SettingsPageTests.cs` | Windows Settings pages with a fake system and opener (nothing real opens): the table's shape (ids, page names, lower-case keywords, rename order, every category named and with a glyph); on the real PC, every page the table offers for its build is one the Settings app knows (skipped when the names can't be read); builds 17763, 22631 and 26100 (pages added, removed, renamed; categories that moved); old names find renamed pages; battery pages; unknown pages, missing tool files and no `ms-settings` handler; the binary scan and its sanity check; `showonly:` / `hide:`, DisallowCpl, RestrictCpl, NoControlPanel (no chip); policies re-read on open, the environment once; keywords (wifi, resolution, dark, path, bluetooth, mic, hidden files, time zone) with the subtitle highlight; main page before the privacy one; All without loose matches and Start-menu tools, `@N`, home recents, an empty `$`; the engine (switch default on, 3 rows, `$`, size 0, switch off hides the chip; an app of the same name first); Enter, elevation, Ctrl+Shift+Enter, Copy link / command, `mmc.exe` for an elevated console; alias names |
| `GlazeSignalTests.cs` | Opening through GlazeWM: recorded `binding_modes_changed` messages through `GlazeClient.Dispatch` (mode on, off, another mode, other events, not JSON), `glazeSignalMode` (default, trim, empty = off, case), `--ensure` and `--keys` parsing and what a second start forwards; a supervised start that finds another launcher forwards nothing and exits with 3 |
| `KeyCatalogTests.cs` | The cheat sheet, on synthetic `config.yaml` files in a temp folder. Ported from the older launcher's `ShortcutCatalogTests`: titles, keys and groups from comments, a group ending at a blank line, "… and follow", binding modes with their own source, `Describe`, `KeyLabel`. New: launcher-driving bindings and modes left out (by name and by `glazeSignalMode`), block lists and YAML anchors, `GLAZEWM_CONFIG_PATH`, the cache (parses only on a change, never writes), missing and invalid files, launcher keys from the settings (custom hotkey, Keys hotkey, emacs keys off), every scope prefix listed; the provider in the engine: list order for an empty `!`, search by title / keys / command / group with subtitle highlights, keyword-only by default and a "Keys" section when sized, `@N`, the pinned error row, Run sends the exact strings in order (a quoted `shell-exec` untouched) and stops at a refusal, Copy actions, inert launcher rows and no Ctrl+digit, settings defaults and clamping, the switch hiding the chip |
| `KeyboardLayoutTests.cs` | English layouts by language ID, the first installed English layout, the restore rule (nothing switched, changed by the user, per-window mode, restore), `switchToEnglish` default and saving |
| `BackgroundWorkTests.cs` | Nothing waits on a disk or server on the UI thread: `PathExistence` (unknown until checked in the background, a hanging server holds back neither the caller nor other paths, stale answers checked again), the home screen's recent files and Windows' recent items on the network, the icon cache (network paths never loaded, least recently used evicted at 1500, a miss retried after a minute), urgent shell-worker work ahead of queued icons |
| `IndexClientTests.cs` | The GlazeIndex client against a fake service on a pipe of its own: a service that never answers gives up after the request timeout, an unexpected reply is null (not an exception), a normal reply; the file provider sends `*base tfs` without the `*` (and asks one row more), `*.zip base` as typed, marks every query word in a file's name, and ranks a hit whose words aren't in the typed order along its path as "any order" |
| `GlazeClientTests.cs` | GlazeWM's tree read tolerantly (missing fields get defaults, a nameless workspace or a window without an id is skipped, monitors always kept), a reply without monitors is an error, a reply GlazeWM never sent doesn't shift later replies |
| `HiddenWindowTests.cs` | Windows their app hid (fake `IWindowStates`): remembered when a managed window leaves the tree hidden, forgotten when back in the tree, shown, closed or after a disconnect; window results (`hidden` badge, Show window, no preview, not on the home screen, listed by `<`) and the `ws N · minimized` badge; an app with only a hidden window (`● hidden`, Show window first, an open window still wins); Show window focusing the new container id after `window_managed`, and doing nothing for a closed window |
| `WorkspaceSyncTests.cs` | With a fake GlazeWM (`GlazeClient.SendOverride`): a reload that isn't answered keeps the new config and is sent again, a refused one puts the old config back, `GLAZEWM_CONFIG_PATH` is the file written, Ctrl+Alt+R syncs when Windows counts other monitors |
| `HousekeepingTests.cs` | Faded frecency scores left out of `usage.json`; the log rolling over past its size limit |
| `WindowsActionTests.cs` | The Windows actions with a fake `IWindowsSession` (nothing real ever runs): matching by name and other words with the subtitle highlight, `@N`, home recents, loose matches only in `>`, sleep and hibernate only when offered (refreshed on open), which actions need a second Enter, Run calls the session and saves frecency before shut down / restart / sign out, the Recycle Bin row (contents, inert when empty), the switch (on by default; off = in no scope, no chip on its own), alias names. `ResultConfirmation`: arm then run, another row or a plain action or a cancel disarms, `Carry` keeps the same result through late results |
| `ClipboardHistoryTests.cs` | Clipboard history with a fake clipboard and keyboard (nothing real is read, written or typed; synthetic text and images; a real SQLite database in a temp folder): the same content to the top keeping its source; private / blank / too-long text and excluded apps never kept; long text kept whole, its start in memory; optional count and age limits sparing pinned entries; settings defaults, clamping and the older keys dropped; switch off deletes the database and images; kept across a restart, or deleted at quit and start; the older `clipboard.dat` imported once (broken: skipped) and deleted; the size cap removes the oldest unpinned entries and their image files; clearing a range or all keeps pinned ones; older entries and deep matches found through the index (not under 3 letters, strict word order, `*`), arriving through `Changed`; images stored as PNG with a thumbnail, the same picture as a DIB deduplicated, found by word, size, program and date; images and files off, a huge or broken image skipped; copied files listed and pasted as files; matching, titles, subtitles and age; the engine (pinned then newest, Pinned badge, not in All at size 0, a section at size 1, the chip); Paste, Copy only (long text and images read from disk; a missing image file forgets the entry), nothing typed when the window is gone; Pin, Ctrl+Delete; the three clears need a second Enter (inert when empty, no usage from an entry's list); rich text: HTML and RTF stored compressed and counted, pasted with the text, the Rich badge, a plain copy of the same text dropping them and a rich one bringing them back, wrapper-only HTML / an oversize format / an excluded app / `richText` off keeping text only, deletes and clears removing them, a version 1 database upgraded with its rows, the wrapper check, CF_HTML offsets and compression; the preview: rows' content previews (equal for the same entry, the timing), long text's first 200 lines read past the cached start with the footer, a long line's character footer, code detection, image / files / RTF / HTML-only previews and a missing image file, the shape; paste as plain text: Ctrl+Shift+Enter and its copy put only the text, plain entries get no extra actions, `pastePlainByDefault` swapping Enter and Ctrl+Shift+Enter |
| `ClipboardPerfTests.cs` | Startup, adding and every keystroke (the in-memory part and the index part) with 10,000 texts and 200 images, or 100,000 and 2,000 with `GLAZE_CLIPBOARD_BENCH=full`; prints p50 / p95 and the slowest index searches (see How it works, Clipboard history speed); generous bounds |
| `PluginTests.cs` | Plugins with a fake plugin on a real pipe of its own (`FakePlugin`): declaration parsing and its warnings, refused declarations, items checked one by one (device paths, URL schemes, lengths, the limit), allowed shortcuts; the connection (CRLF, BOM, 10 bad lines, an over-size line, a request timing out and cancelling); the host (connect, push, search like any provider, its chip, prefix and section, own scope in the plugin's order, disconnect removes it all; keywords and no loose matches in All; instances merged with their names, shared searches once; actions: default first, the plugin's shortcut over a built-in's, `actions` narrowing; invoke success with its params, errors with the plugin's message, a gone item hidden, no answer = go on after 1.5 s; query mode answered late, in the plugin's order, "Show more", too short for All, a loose query sent without the `*` and with `loose`, the text sent as typed with its case; switched off and on; prefix conflicts and the user's override; misbehaving plugins disconnected; bursts of lists applied at most every 100 ms); manifests; and the sample stdio plugin in `docs/plugins/projects` run from its manifest through PowerShell 7 (skipped without `pwsh.exe`). Previews and superseding: `supersedes` needs `plugin.pid` and only names `browserTabs`; the `preview` hint; `preview` replies (JPEG and PNG, no picture, another type, bad base64, bytes that aren't the type, too large); `PreviewAsync` asks the instance with the item's id, data, width and visibility, and is cancelled with `$/cancelRequest`; superseding lasts while the plugin is connected and switched on |
| `BrowserHostTests.cs` | The browser host's own copy: nothing copied while the host isn't registered, a manifest naming the launcher (an older build) moved to the copy, one naming another host left alone, no host next to the launcher leaves the manifest, a running copy (a mapped native DLL stands in) moved aside and deleted once free, the old `chrome-extension://` launch recognised. The relay itself is tested in `browser-host/` (`cargo test`). |

Write new tests against the launcher's types, with `TestData` (snapshots, windows, a settings file in a temp folder) and
`FakeProvider`. A feature that changes pinned behaviour on purpose updates the test in the same commit.

## Known issues and unverified

- **Browser extension (2026-12-07):** checked live on the work PC in Edge 158 (the unpacked extension in the user's
  profile, the host registered per user, the branch's launcher run in place of the installed one for the check and put
  back): every tab listed with its URL (a background tab found by its URL), Switch to tab (the window focused through
  GlazeWM) and Close tab on test tabs, the extension reconnecting by itself after the relay was killed and across a
  launcher restart (within half a second), one row per tab (the built-in row superseded), the URL highlighted in place,
  a background test tab's picture from the cache ("captured just now"), and hover capture of a never-viewed test tab
  (switched back to the tab in front). Not checked: Chrome, two profiles, a GlazeWM workspace switch on Enter from
  another workspace, pictures of real pages over time, the extension's rows in `^` and the Browser tabs section live
  (`scope`, added after the live check; covered by tests). With the extension connected, page aliases (`url:…`) and
  favorites' open status
  still come from the built-in reader. Superseding is per browser process, so a second profile of the same browser
  without the extension loses its built-in rows too. Hover capture visibly switches tabs for about 200 ms and changes the
  browser's last-used order. Edge shows its "Turn off developer mode extensions?" prompt at each start for an unpacked
  extension.

- **Paths and environment variables (2026-12-07):** deployed and checked live on the work PC through the pipe (snapshots):
  `%user` (USERNAME, USERDOMAIN, USERPROFILE… and the all-users folders), `%appd` (APPDATA and LOCALAPPDATA, with Open and
  → browse), `C:\Win` (Windows on top), `~\Doc` (Documents, then .docker), a secret-named variable masked, and a pasted
  `C:\\…\\…` path with doubled backslashes resolving to its folder. Not yet checked by hand:
  the `%` chip with the real registry (a variable set while the launcher runs showing on the next open), `.\` typed in All
  (the Apps chip giving way), → on a network folder and on a local one, `%appdata% code`, a path in the browse filter,
  the private copy of a secret (absent from both clipboard histories), Edit environment variables, and the two Settings ›
  Search rows. A share listed directly is capped at 2000 items and kept 30 s, so a file added meanwhile shows later.

- **Window preview (2026-12-07):** deployed and checked live on the work PC (three 1920×1080 screens at 100 %) through
  the pipe, with screen captures around the launcher: windows on other workspaces, a minimized (cloaked) window, an
  active and a background Edge tab (its note), an Explorer window, a running app (Teams), `#` (the window in front);
  right of the launcher (10 px gap, top-aligned), `left` and `below` (centred under it) through a hand edit of
  `preview.position`; hidden when no row matches; Settings › General shows the switch, the width and the position boxes,
  and Space on a position box saves it and unchecks the others. Not checked yet: arrowing fast with the real keyboard
  (flicker), the auto fallback on a small or scaled screen, a monitor change while open, a plugin item with a window, an
  elevated window, and whether a window on another workspace updates live or shows its last frame. A window DWM refuses
  shows no preview.

- **Order in All (2026-12-07):** built with unit tests; the Settings › Search list (Move up / down, Alt+↑ / ↓ keeping the
  focus, Reset to default, the notes) isn't checked by hand yet, nor a hand edit of `search.sectionOrder` taking effect.

- **The window in front (2026-12-07):** see the change log entry for what was checked live. Not yet checked by hand: `#`
  and Alt+Shift+0–9 with the real keyboard (the hotkey reaching the launcher while it's open), Explorer with real
  selections (many files, a zip, a share, This PC, a tabbed window whose active tab isn't the first), Duplicate
  this folder landing next to the original, the VS Code rows' launch, Move to monitor's run (listed live, not run), Toggle
  fullscreen and Minimize on real apps, and the home row with the switch on.
  Explorer's selection is read when the launcher opens; a selection changed while it's open isn't seen until it reopens.
  In the `#` list Ctrl+1–9 runs list rows (as in any Ctrl+K list), not workspaces; `#3` ↵ is the typed way. GlazeWM
  3.10.1 reports `shownOnTop: false` for a window it keeps on top; the launcher reads `WS_EX_TOPMOST` instead, so a
  floating window that is topmost on its own also shows "Stop keeping on top".

- **Open another / Restart as administrator (2026-12-07):** checked live on the work PC through the pipe (`show`,
  `query:`, `actions`, `enter`, `snapshot`): on a throwaway PowerShell WinForms window, Ctrl+K listed Open another as
  administrator and Restart as administrator (`pwsh.exe`) between Open file location and Close window; filtering
  `restart` and one Enter armed the red "Press ↵ again to restart pwsh.exe as administrator (closes its window; unsaved
  work may be lost)", and Esc cancelled it (the window stayed open). An Explorer window had neither row. The real Win32
  reads were checked on the running windows (elevation `No`, arguments read, msedge's same-exe children found). **Not
  checked here, because this PC has no administrator rights (a UAC prompt asks for an administrator's password): check by
  hand at home** the second Enter (UAC first, then the app closes and comes back elevated with its arguments, e.g. Notepad
  with the hosts file), a declined prompt (nothing closed, nothing shown), Cancel on "Save changes?" (no relaunch after
  `restartTimeoutSeconds`, tray notification), a browser or Terminal with several windows, Open another on a packaged app,
  whether an elevated window's token can be read from the unelevated launcher (the `administrator` subtitle and no rows;
  if not, only Open another shows there), and what the relaunch does when the helper runs as a different administrator
  account (over-the-shoulder UAC: the app then runs as that account, as with any `runas`).
- **Aliases for every kind (2026-12-07):** checked live on the work PC through the pipe with test aliases (all removed
  after; `settings.json` put back from its copy): Ctrl+K › Add alias… on an indexed file (`?`), then the alias and a
  prefix of it found it in All as the top hit with the tag; on a key in `!` (found in All, where keys are kept out); on a
  browser window (the alias went on its app: the window and the app both found); on the active Edge tab (`url:` with the
  full address; found the tab); on an Explorer tab (its folder's `path:`; found the tab and the folder). Hand-added a
  missing file (not shown in search; "(not found)" on Settings › Aliases with Remove not found enabled) and a page that
  isn't open (the "Page · not open" row). Settings › Aliases showed the switch, the kinds and targets; the `>` Aliases
  command opened the page. Not checked live: clipboard entries (unit-tested; avoids pinning the user's entries), the
  switch turned off, the Filter box, Rename and Remove not found clicked, folder browsing rows. A page alias is the exact
  address, so a page whose address changes as you use it (a mail inbox) is found only at that address.
- **Calculator (2026-12-07):** checked live on the work PC through the pipe (`show`, `query:`, `actions`, `enter`,
  `snapshot`): `=12*7` (chip, row, `12 × 7 · 0x54 · 0b101_0100`, footer), `200 + 15%` typed in All (pinned row, 230, no
  `* any order` hint), `note` in All (no calculator row), `=1/0` (the inert error row), `=1.5gb in mb` (1,536 MB with the
  bytes; Ctrl+K lists Copy result, Paste into the previous window, Copy expression), Enter copying `1536 MB` into the
  clipboard and its history (the test entry was deleted and the user's clipboard put back), and `ans*2 in kb` after it.
  **To check by hand:** Ctrl+Enter pasting into real apps, the real keyboard (a Hebrew layout), whether the pinned row
  ever gets in the way of an ordinary search in All.
- **Present mode (2026-12-07):** checked live on the work PC through the pipe's `present:key:` (it goes through the real
  catalog, overlay and outcome; synthetic keys are dropped, so an agent can't press real ones): GlazeWM keys with "also",
  a real `→ <app>` outcome after GlazeWM moved focus, `resize` mode's plain keys with its tag and ×2, the roll, the inside
  keys only while the launcher is open, typing and unknown chords showing nothing, the click ripple, the badge, following
  the focused monitor, off removing the hooks; GlazeWM manages none of the windows. Installing the hooks raised nothing
  in Defender's log. **To check by hand:** the real keyboard and mouse (holding a key, Alt+Tab, Win keys, AltGr on a Hebrew
  layout), Enter in the launcher with its outcome, `top` position and the sizes, 125/150 % and mixed-DPI monitors, a
  GlazeWM restart while it's on (the hook is reinstalled on reconnect), and screen sharing in a meeting. The display
  choice (later the same day) was checked live on three 1080p monitors: a picked display (overlay, badge, ripples only
  there), Primary, a missing display (follows focus), the settings page's list; "Keep the lines until the next key" kept a line
  past 6 s. Still by hand: unplugging and replugging the picked display, docking, and mixed scaling.
- **Fuzzy search (2026-12-07):** to check by hand: highlights of words-in-order and `*` matches in real rows (title and
  URL both marked for a split match), the `loose` chip, the "Try *…" row clicked with the mouse, `^*base tfs` typed with the real keyboard,
  and whether `*` rows feel too loose in All. A browser tab's URL is known only for the active tab of each window (UI
  Automation reads one address bar), so `*repos _git` finds only active tabs by URL; favorites always have theirs.
- **Tab workspace actions (2026-12-05):** both actions passed live with two tabs in disposable Chrome, Edge, and File
  Explorer windows. Each test moved the same window between monitors and activated the tab selected in the launcher.
  Browser tab moves on the Windows 10 1809 guest are pending.
- **Workspace actions (2026-12-05):** verified at home with a disposable Notepad window across two monitors. App Enter
  focused the existing window, Bring moved it to the current workspace, and Shift+Move sent it back while keeping
  workspace focus. The Window result moved that same window back and followed it. The original ChatGPT scenario still
  needs a check by hand.
- **Focus border (2026-12-05): deployed and on at home (Windows 11), with GlazeWM's own borders off.** Checked: the
  first build, with the border forced on for the test (the real `settings.json`, backed up): the log said "focus border: on", and the ring window sat 3 px around Chrome's visible frame
  at 100 %, directly below it in the Z-order, not managed by GlazeWM. After the rounded corners: the four strips sat
  around Chrome's frame (top and bottom 11 px tall), and a screen capture of the top-left corner showed the smooth 8 px
  curve hugging Chrome's own rounded corner. With GlazeWM's borders off, a capture of the focused window's corner showed
  only the ring (GlazeWM's thin inner line gone). Not checked yet: following a focus change,
  a drag, a resize, a workspace switch and a closed window; a floating window over tiled ones; fullscreen and maximized;
  125/150 % and mixed-DPI monitors; a DPI-unaware app; the Settings › General controls with the real mouse; and on
  Windows 10 1809, where it matters. Windows 11 doesn't round every window (some apps opt out, and maximized windows have
  no border): around a square window the ring's inner curve is hidden by the window, so only the outer edge is round.
  A window that isn't GlazeWM's (the launcher, a tray menu) taking the foreground leaves the ring on GlazeWM's focused
  window, as GlazeWM's own border does.
- **Tray icon (2026-12-05): deployed; the real launcher's icon is registered** (`Shell_NotifyIconGetRect` found it at the
  right of the primary taskbar). Not checked by hand: the left click opening Settings, the right-click menu and each of
  its items, Enter on the focused icon, the icon's look at 100/125/150 % and on a secondary-monitor taskbar, re-adding
  after Explorer restarts, and on Windows 10 1809. The menu is the plain Windows menu (light), not the launcher's
  palette. A crashed launcher leaves its icon until the pointer passes over it (Windows removes it then).
- The 1.0.2 self-contained launcher opened in the Windows 10 1809 guest after the installer retry in Hyper-V
  Basic Session. Clean installation, sign-in startup, component upgrades, and Windows 11 verification are pending.
- **Home rollout:** the launcher and supervisor are installed. The manual workflows in the backlog still need checks.
- **Plugins (2026-12-04): VS Code 0.1.1 connected at home and published tabs and recent folders.** Multi-window focus,
  action shortcuts, and Restricted Mode still need hands-on checks. Office checks through the pipe included
  commands: the sample stdio plugin from its manifest (added to the plugins folder → picked up within a second; started on
  `#alp`; its chip, row, folder icon, ↵ Open in VS Code, browse and Terminal shortcuts; started again by `refreshOnOpen`
  when the launcher opened; ended with the old launcher by the job object; stopped when its manifest was removed); a
  scripted live plugin on the pipe (its chip and `{` prefix, a "Live tabs" section in All with the `ws 11` chip from a
  window reference, Ctrl+W → the plugin's error in red on the row, ↵ → invoke, the launcher closed and GlazeWM focused the
  item's window, disconnect removed its chip); Settings › Search › Plugins (switches, states, rows, prefixes). Covered only
  by tests: query searches, several instances of one plugin, switching a plugin off and on, prefix conflicts, misbehaving
  plugins. Not checked: the switch and fields in Settings with the real mouse and keyboard, focusing a window GlazeWM
  doesn't manage, the `text` and `window` bases with a real plugin. The first real plugin, the VS Code extension, is in
  the separate repository [`mihaelfi/glazelauncher-plugins`](https://github.com/mihaelfi/glazelauncher-plugins).
- **Clipboard history store (2026-12-07): see the change log entry for what was checked live.** Known limits: the size cap
  is kept approximately (each round removes the estimated excess, and the full-text index gives space back as it merges,
  so the file may stay a little over the limit for a while); queries of 1–2 letters search only the newest 2,000 entries
  (the trigram index can't look up shorter terms); the index's hits for several words can take up to about 0.1 s with
  100,000 entries (in the background; every hit is checked with the launcher's own matching, reading a long text whole);
  formats other than text, HTML, RTF, images and file lists aren't kept; an entry deleted or pinned
  from a row that was bumped meanwhile (copied again) is left as it is until the list refreshes.
- **Clipboard rich text (2026-12-07): not checked by hand.** Unit-tested with a fake clipboard. To check: copy formatted
  text from Word, Outlook, Edge and VS Code, then paste it from `"` into Word and Outlook (the formatting should stay;
  the launcher writes CF_HTML and RTF back as the exact bytes it read, through WPF `MemoryStream` data); copy a large
  Excel range (the launcher must stay responsive while Excel renders its HTML: the read is on its own thread); and check
  that the history still records copies after the reader-thread change (`OpenClipboard(NULL)`); Ctrl+Shift+Enter on a
  Rich entry pasting plain text into Word, and `clipboard.pastePlainByDefault` swapping it with Enter.
- **Clipboard preview (2026-12-07): not checked by hand.** The content model is unit-tested; the WPF view
  (`PreviewWindow.ShowContent`) isn't. To check: arrowing through `"` (text, a long text with its footer, code in the
  monospace font, an image, copied files, a Word copy as a white page, a browser copy with the HTML note), the shape
  following the content, swapping between a window row and a clipboard row, and `preview.clipboard` off.
- **Clipboard history (2026-12-02): pasting into real apps is unchecked.** Checked live with synthetic text: the listener
  starts with the launcher; `"glz` lists the entries newest first with the right subtitles; a copy marked
  `ExcludeClipboardContentFromMonitorProcessing` isn't kept; copying the same text again moves it up; a match deep in
  multi-line text (`"needle`) shows and highlights; Shift+Enter copies; Ctrl+Delete forgets the entry; `>clear clip`
  arms in red and the second Enter empties it ("Nothing copied yet"); no `clipboard.dat` is written while `persist` is off.
  Real Alt+Space, typed `"needle` and Enter ran Paste, and Ctrl+V reached the window that had been in front. Not checked:
  pasting into Notepad, a browser field and a terminal, a mouse click on a row, a real password manager, and
  `clipboard.persist` across a restart (now replaced by the database, 2026-12-07). Known limits: an elevated window (an admin terminal) ignores the Ctrl+V (Windows blocks typed input from a
  normal program into it), so the text is only on the clipboard; apps that paste with
  another key (some terminals use Ctrl+Shift+V) get Ctrl+V.
- **Windows Settings pages (2026-12-07):** checked live on the work PC (Windows 11, build 26300) through the pipe's
  `query:` and one real open (Display). **To check by hand:** on Windows 10 1809 (the air-gapped PCs) that the Settings
  binaries' page names are read (`settings pages: build 17763, N page names` in `launcher.log`; fewer than 100 falls back
  to the table) and that the pages shown open the right page; a PC with `SettingsPageVisibility` or `NoControlPanel` set;
  the UAC prompt for Disk Management and Windows Features at home (admin) and here (no admin: Windows asks for an
  administrator's password); Run as administrator on a classic tool; and that the category glyphs read well on 1809's
  Segoe MDL2 Assets.
- **Windows actions (2026-12-02) were checked live only up to the confirmation step** (through the pipe). Lock, Sleep,
  Hibernate, Shut down, Restart, Sign out, Turn off screen and Empty Recycle Bin have not been run by an agent, on
  purpose. Unverified: Sleep on a Modern Standby PC (it turns the screen off; whether Windows then enters standby as
  after the power button), `SC_MONITORPOWER` posted to the hidden launcher window, and what the supervisor does when the
  launcher ends during sign-out or shutdown (the same as with the Start menu's).
- **PowerToys Run must stay off** (it was turned off on 2026-11-27). If it is turned back on, it takes Alt+Space again:
  `RegisterHotKey` fails with error 1409, and the launcher keeps retrying every 5 s.
- Not yet checked: Ctrl+1…9 from the keyboard, and `@N` launches of apps that start slowly or
  hand off to another process (only Notepad silent → ws 23 was tested). Store apps whose process name doesn't match their package
  may need an entry in `PackagedProcessAliases`.
- Browser tab search depends on the tab controls Chrome and Edge expose through accessibility. Fullscreen and collapsed tab groups have not been checked.
- **Browser tabs v2 (2026-11-30) are not deployed or checked live in the launcher.** Checked: unit tests, and a throwaway
  harness calling the real read on an open Edge window: tabs, the active tab and its URL found (Edge's address bar
  includes the scheme), 25–110 ms. Not yet checked: Chrome (its address bar leaves out `https://`), Edge with vertical
  tabs, a window whose address bar is being typed in (its text is taken as the URL until the next open), PWA / app
  windows without an address bar (the walk then runs its full 180 nodes), and the new checkbox from the real window.
- **Site icons (2026-11-30) are not deployed or checked live in the launcher.** Checked: unit tests, and a throwaway
  harness on the open Edge window with the real databases (copied to a temp folder, deleted after): 5 of 6 tabs got an
  icon, the active one included; the first pass (copies and lookups) took about 0.4 s on the background thread, cached
  lookups 0 ms; deleting the copies worked while Edge ran. Not yet checked: Chrome, several browser profiles, the row
  swapping glyph → icon in the real window, the icon at 125/150 % scaling, `cache\` gone after Quit and after a
  supervisor restart, and turning the setting off. The copies can be large (History grows to tens of MB); they're
  refreshed at most once a minute, only on launcher opens.
- **Browser favorites (2026-11-30) are not deployed or checked live in the launcher.** Checked: unit tests on generated
  `Local State`, `Bookmarks` and `History` files, and an offscreen render of the Search page. Not yet checked: real
  Edge and Chrome bookmark folders and several profiles, the badges against real tabs, Enter's live check (a candidate tab
  is visibly selected for a moment, up to 600 ms each, and the original comes back when none is the page), the new tab
  landing in the focused window (a 150 ms wait after focusing, as in the older launcher), `--profile-directory` with a
  second profile, Shift+Enter and Ctrl+Enter, the Add/Remove folder buttons with the real mouse, and `cache\favorites\`
  gone after Quit and when `detectOpen` is turned off. A favorite of another profile now goes to a window of its own
  profile (2026-12-07; see the next item). With `detectOpen` on and favorites present, the address
  bars are read on every open even when `browserTabs.matchUrls` and `siteIcons` are off.
- **Background tab URLs (2026-12-07) are not deployed or checked live in the launcher.** Checked: unit tests, and the
  rule against the live Edge window's 3 tabs and a copy of its History (deleted after). Not yet checked: the rows updating
  when the guesses arrive, many tabs (the lookup time), Chrome, single-page apps whose title changes without a visit, and
  a page alias on a background tab. A guess is the newest visit with that title, so a tab left open on an older page with
  a title another page took since shows that page (marked `?` only when History has both).
- **Window profiles (2026-12-07) are not deployed or checked live.** Checked: unit tests, and the live Edge window here
  (one profile; title `… - Work - Microsoft​ Edge`, profile button `EdgeAvatarToolbarButton` "Work Profile", Local State
  `name` "Profile 1" with `shortcut_name` "Work"). Not yet checked: two Edge profiles side by side, Chrome with several
  profiles (its accessible window name and profile button), InPrivate and Incognito windows, a favorite of a profile
  with no window (a new window on this workspace), and other languages (the private words are English).
- **Tab screenshots (2026-12-07) are not deployed or checked live in the launcher.** Checked: unit tests and the real
  capturer on the Edge window here. Not yet checked: the preview swapping to the picture (the window shows for a moment
  first), a window on another workspace (cloaked) or minimized (no picture), Chrome, 125/150 % scaling, many windows
  (one capture each per open, about 35 ms on the capture thread), and an InPrivate window left alone. A page that
  changed without changing its title still shows the older picture, with its age.
- **Favorites in Recent (2026-12-07, `home.favorites`, off by default) is not deployed or checked live.** Unit-tested in
  the engine; not yet checked with the real home screen.
- Windows a tray app hid before the launcher started (or while GlazeWM was down) aren't known, so they aren't listed; the
  app result's Open relaunches the app instead. Not checked with a real tray app (no Signal or Discord here). Deployed
  and checked live through the pipe (2026-12-07) with throwaway windows hidden by `SW_HIDE`: a WinForms window showed
  as `hidden` / "Show on ws 31" and Enter brought it back managed and focused; Character Map's app row showed
  `● hidden` / "running, window hidden" and Enter brought its window back; a minimized window showed `ws 31 · minimized`.
- The Windows PowerShell app result never shows `●` for a PowerShell window (open or hidden), unlike Character Map; its
  shortcut's match ids don't seem to include `powershell` (found 2026-12-07, not investigated; backlog).
- **Shortcut folders (2026-11-30) are not deployed or checked live in the launcher.** Checked: unit tests (real `.lnk`
  and `.url` files in temp folders, a watcher, the engine) and an offscreen render of the Search page. Not yet checked:
  a real shortcut folder with the user's shortcuts (an unreachable share among them: the launcher must stay quick), the
  icons of `.lnk`/`.url` rows and the glyph on network rows, Enter on a network folder (Explorer opens and waits for
  the server, the launcher doesn't) with `folders.openIn` `window` and `tab`, an app shortcut with arguments, a `.url`,
  Add folder… with the real folder picker, editing a badge, and the watcher picking up a new shortcut while the
  launcher is resident. Run as administrator on an app shortcut runs the target exe, so the shortcut's arguments are
  not passed (backlog).
- **Aliases and result actions (Ctrl+K)** were confirmed by the user with the real keyboard on 2026-11-28. Not yet checked:
  hand edits of `aliases` in `settings.json`, a command alias, and Shift-click on action rows.
- **The workspace keys need the launcher.** The supervisor restarts it after any crash at once and after a hang in about
  11 s; keys pressed in between do nothing. If the supervisor itself isn't running (Quit, or it was never started), a
  crash leaves the keys dead until GlazeWM is restarted or the supervisor is started again.
- Workspace manager, checked by the user on 2026-11-27: the real keys, the snappier Alt+N, "PC screen only", "Second screen
  only" (the primary going away) and back to Extend, with merge and restore. Not yet checked: three or more monitors, and
  merges where the target slot already has windows on a real display change (the "moved" path; only seen in the first test).
- The settle watch can only fix windows GlazeWM manages; an app that moves itself more than 30 s after a display change
  needs Ctrl+Alt+R.
- **The window rescue was checked end to end on the GlazeWM-exit path** (2026-11-28): `Stop-Process glazewm` with
  Windows Terminal and Docker Desktop on a hidden workspace; both were uncloaked 3 s later and the next GlazeWM adopted them.
  Not yet checked: the reconnect path (a new GlazeWM up within 3 s of the old one dying).
- **Run as administrator was confirmed by the user** (2026-11-28) with the real keyboard: approving and cancelling UAC for
  PowerShell 7 (Win32), Terminal and WhatsApp (packaged). `runas` on `shell:AppsFolder\<id>` worked for all of them; the exe
  fallback never ran. **A cancelled prompt logs nothing:** no `UAC prompt cancelled` line appeared, so ShellExecute on an
  AppsFolder item apparently returns success and the elevation (or cancel) happens later in the shell. The 1223 branch is
  then only reached through the exe fallback. Harmless (nothing is logged as an error), but the log can't tell a cancel from
  a launch. Not checked: whether GlazeWM, which runs unelevated, can tile or move the elevated window (Windows blocks
  input from lower-integrity processes).

- **Open with and the settings window** (2026-11-28) were checked through the pipe, snapshots and UI Automation only (see
  the change log). Not yet checked with the real keyboard and mouse: Add app… and Browse… (file pickers), editing rule
  fields, rename and remove of an alias, drive check boxes, Add folder… and Save names on the File index page, and
  opening a file through a Windows handler (`IAssocHandler.Invoke`) and through a rule with a real app.
- **Choose an app… lists every indexed copy of an exe** (`notepad` lists eight Wine `notepad.exe` files from Steam's
  Proton folders). Ranking or grouping by folder is in the backlog.
- **Opening through GlazeWM (`glazeSignalMode`, `--ensure`):** the home launcher took focus from the GlazeWM mode
  event. Cold start through `--ensure` and Esc ending a mode left on still need checks. `--ensure` while the launcher is down starts
  an unsupervised copy (as `--show` does); a supervisor restarting the launcher at the same moment replaces that copy
  (exit code 3, 2026-12-02; before, its copy exited with 0 and ended the supervisor). Checked by unit tests only.
- **The English keyboard switch (`switchToEnglish`, 2026-11-30) is not deployed or checked live.** It is the older
  launcher's code, which the user used daily; checked here by unit tests only. To check: Hebrew → open (English) →
  close with Esc and by clicking another window (Hebrew back in both), changing the language while open (left as set),
  and a run with the setting off.
- **The tab badge (2026-11-30) was checked offscreen only** (a throwaway harness rendering the real row template with
  the Edge icon at 100 % and 150 %). Not yet checked in the installed launcher, and with Chrome's icon.
- **Explorer tabs (2026-11-30) are not deployed or checked live in the launcher.** Checked: unit tests, and a throwaway
  harness on a real Explorer window through `ExplorerTabs` on an STA worker: read (folder, tab window, active tab), a new
  tab with a folder (about 0.5 s) and selecting the first tab again (about 0.2 s, confirmed by the tab's window). Not yet
  checked here: switching to a tab on a hidden workspace, two tabs with the same name, a network folder's tab, Explorer
  set to show full paths, how long a read takes with many windows, and `folders.openIn = tab` from the real launcher
  (Enter, Shift+Enter, the footer). Only Explorer windows GlazeWM manages are listed and reused. Reading and switching
  share the shell worker with icon loading, so a hung Explorer delays icons (never typing); a new tab can hold the worker
  for up to about 6 s if Explorer doesn't respond.
- **The General and Search pages and the configurable hotkey (2026-11-30) are not deployed or checked live.** Checked:
  unit tests, and an offscreen render of both pages. Not yet checked: Change… with the real keyboard (Win combinations,
  and whether Alt+Space reaches the field instead of opening the window's system menu while it waits), a key another
  program holds (the status line and keeping the old key), a hand edit of `hotkey`, hidden scope chips after switching a
  provider off, and the window width on a monitor with different scaling.
- **The Refined Steel restyle (2026-11-29) was checked offscreen only** (a throwaway harness rendering the real XAML with
  fake results, plus a 100 % DPI on-screen capture of the window region). Not yet checked on the installed launcher:
  the chamfered region at 125/150 % scaling and when moving between monitors with different scaling, the selection
  motion with the real keyboard, and the Enter hint for files with an Open with Enter rule (it shows the rule's title).
- **The keyboard-shortcut cheat sheet (`!`), the Keys hotkey, `--keys` and Ctrl+J / N / P (2026-11-30) are not deployed
  or checked live.** Checked: unit tests; a read-only parse of the real `config.yaml` (35 GlazeWM rows, the Alt+Space
  launcher binding and the `glazelauncher-open` mode left out, the file unchanged, about 50 ms on first use); an
  offscreen render of the `!` list (empty, `move`, `ctrl+`) and of the General and Search pages. Not yet checked:
  Enter on GlazeWM rows from the real launcher (focus goes back to the previous window first; a `focus --direction` or
  `move --workspace` row should act on it), `shell-exec` rows (the program starts from GlazeWM), entering `resize` mode
  from a row, the Keys hotkey with the real keyboard (open, switch to `!`, close) and Change…/Clear on its field, a key
  another program holds, `--keys` from a GlazeWM keybinding, editing `config.yaml` while the launcher is resident (the
  next open shows the change), Ctrl+J / N / P with the real keyboard in the results, the Ctrl+K list and while browsing,
  and the keycaps at 125/150 % scaling. `InLauncher` (the in-launcher key list) is kept in step with `HandleKey` by hand.
- **Fitting to the screen (2026-12-02) was checked live on one 1920×1200 screen at 150 %** (640×520 DIP, the list
  scrolls, the footer stays, a short list still shrinks the window). Not yet checked: a real monitor change while the
  launcher is open, opening on a monitor whose scaling differs from the one it last opened on (WPF rescales the window on
  `WM_DPICHANGED`; the fit uses the target monitor's scale), and a visible taskbar (GlazeWM hides it on this PC, so the
  work area equals the screen).

- **The review fixes (2026-12-02) were checked live through the pipe only.** Not yet checked by hand: Alt+Space and the
  workspace keys after the restart, a recent file on a share that's offline (the home screen should open at once and
  leave it out), Enter on an Explorer tab right after start (no wait behind icon loads), Open with › a Windows app,
  swapping the two hotkeys in `settings.json`, and a docking change where GlazeWM is slow to reload (the log says
  "didn't answer the config reload; keeping the new config.yaml"). Network files now show a glyph, not their icon.

**Testing tip:** a throwaway WinForms window (`[System.Windows.Forms.Application]::Run($form)` from a background PowerShell)
is a safe target for window tests. To see a `snapshot`, have GlazeWM copy it out of the real `%LOCALAPPDATA%`
(`command shell-exec --hide-window cmd.exe /c copy /y %LOCALAPPDATA%\GlazeLauncher\snapshot.png <folder>`), because the
agent's shell only sees its redirected copy.

## Backups

- On the work PC (2026-12-07), `<install>.before-console-apps-20261207-230824` before console apps showed their open windows.
  The browser extension's relay (a second `GlazeLauncher.exe` that Edge starts) kept `GlazeLauncher.exe` and `.dll` locked,
  so those two were renamed to `*.old-20261207-230830` (the relay runs on from them) and can be deleted once Edge restarts it.
- On the work PC (2026-12-07), `<install>.before-index-qos-20261207-224957` before power throttling was turned off at start.
- On the work PC (2026-12-07), `<install>.before-paths-env-20261207-211743` before typed paths and environment variables (`%`),
  and `<install>.before-paths-fix-20261207-212130` before the two typed-path fixes from the live check.
- On the work PC (2026-12-07), `<install>.before-front-window-20261207-200403` before the window in front (`#`).
- On the work PC (2026-12-07), `<install>.before-run-elevated-20261207-194025` before Open another / Restart as administrator.
- On the work PC (2026-12-07), `<install>.before-aliases-20261207-191045` before aliases for every kind of result; the
  launcher settings were copied to `settings.json.before-aliases-20261207-191028` before the live check and put back after.
- On the work PC (2026-12-07), `<install>.before-calculator-20261207-184050` before the calculator (`=`).
- On the work PC (2026-12-07), `<install>.before-settings-pages-20261207-180555` before the Windows Settings pages (`$`).
- On the work PC (2026-12-07), `<install>.before-plugin-query-case-20261207-165705` before query-mode plugins got the typed text.
- On the work PC (2026-12-07), `<install>.before-present-display-20261207-154355` before present mode's display choice; the launcher
  settings were copied to `settings.json.before-present-display-20261207-154428` for the live check and put back after.
- On the work PC (2026-12-07), `<install>.before-present-mode-20261207-152608` before present mode.
- On the work PC (2026-12-07), `<install>.before-clipboard-db-20261207-144459` before the clipboard history store.
- On the work PC (2026-12-07), `<install>.before-loose-hints-20261207-134408` before the loose-mode hints.
- On the work PC (2026-12-07), the installed launcher folder was copied aside as `<install>.before-fuzzy-20261207-104134` before the
  fuzzy search update (the office install has no supervisor; GlazeWM starts the launcher).
- `.glzr\launcher\before-tab-workspace-actions-20261205-150914\`: top-level installed files before the tab actions update.
- `.glzr\launcher\before-workspace-actions-20261205-143243\`: top-level installed files before the workspace actions update.
- `.glzr\launcher\before-rounded-border-20261205-144203\`: before the rounded, anti-aliased border (top-level files).
- `.glzr\launcher\before-focus-border-20261205-143109\`: before the focus border (top-level files). The launcher settings
  backup is `%LOCALAPPDATA%\GlazeLauncher\settings.json.before-focus-border-20261205-143127` (before `focusBorder.mode`
  was set to `on` for the live check). `settings.json.before-border-cleanup-20261205-145033`: before that test key was
  removed again (the border is now on by default everywhere).
- `.glzr\launcher\before-border-everywhere-20261205-145024\`: before the border became on by default on Windows 11 too.
- `.glzr\launcher\before-tray-icon-20261205-135712\`: before the tray icon (top-level files of the installed folder).
- `.glzr\launcher\before-office-release-20261204-232804\` holds the previous launcher and supervisor. The launcher
  settings backup is `%LOCALAPPDATA%\GlazeLauncher\settings.json.before-office-release-20261204-232804`.
- `.glzr\launcher\before-workspace-focus-20261127-150241\`: before the workspace focus fix
- `.glzr\launcher\before-motion-and-matches-20261127-152447\`: before the animation and highlight update
- `.glzr\launcher\before-provider-ranking-20261127-154402\`: before the provider and ranking update
- `.glzr\launcher\before-store-filter-20261127-160536\`: before the Store placeholder filter
- `.glzr\launcher\before-known-folders-20261127-161208\`: before the known-folder provider
- `.glzr\launcher\before-folder-icons-20261127-161907\`: before the Windows folder icon update
- `.glzr\launcher\before-browser-tabs-20261127-162737\`: before extension-free browser tab search
- `.glzr\launcher\before-minimized-and-goto-20261127-181846\`: before minimized-window restore and the go-to-workspace result
- `.glzr\launcher\before-crash-recovery-20261127-182352\`: before crash recovery
- `.glzr\launcher\before-workspace-manager-20261127-185520\`: before the workspace manager
- `.glzr\launcher\before-supervisor-20261127-192822\`: before the supervisor
- `.glzr\launcher\before-result-actions-20261127-194948\`: before result actions and the settings file
- `.glzr\launcher\before-aliases-20261127-224525\`: before aliases
- `.glzr\launcher\before-window-rescue-20261128-100413\`: before the window rescue
- `.glzr\launcher\before-file-search-20261128-110655\`: before file and folder results
- `.glzr\launcher\before-run-as-admin-20261128-104516\`: before Run as administrator
- `.glzr\launcher\before-list-wrap-20261128-112255\`: before ↑ ↓ wrap-around
- `.glzr\launcher\before-file-shells-20261128-120346\`: before shells in a file's folder
- `.glzr\launcher\before-action-list-20261128-155246\`: before the shell submenu, numbered rows and bold matches
- `.glzr\launcher\before-folder-browse-20261128-160057\`: before folder browsing
- `.glzr\launcher\before-scopes-20261128-162650\`: before sections, scope chips and prefixes
- `.glzr\launcher\before-recent-exclude-20261128-163734\`: before recently opened files and Exclude from the index
- `.glzr\launcher\before-open-with-settings-20261128-164636\`: before Open with and the settings window

## Change log

Newest first.

### 2026-12-07
- **The browser extension's host no longer locks the launcher's folder.** Edge kept the relay (`GlazeLauncher.exe` started
  as the native messaging host) running from the installed folder, so deploys had to rename the locked exe and dll. The host
  is now `GlazeBrowserHost.exe`, a small Rust relay (new `browser-host/`, about 190 KB, `cargo test`: the same messages,
  limits and back-off as the C# relay, with overlapped pipe I/O), deployed next to the launcher and run from a copy in
  `%LOCALAPPDATA%\GlazeLauncher\browser-host\`. New `BrowserHost.cs` refreshes the copy at launcher start (a running copy is
  renamed aside and deleted later) and moves a manifest that still names `GlazeLauncher.exe` to it; a browser starting
  the launcher through such a manifest gets the same and the launcher exits (the extension reconnects). Removed
  `BrowserBridge.cs` and its tests (`BrowserHostTests.cs` is new). Installer: the launcher component carries the host,
  setup copies it the same way and the manifest names the copy (`Setup.psm1` `Copy-BrowserHost`); the plugins
  repository's `Register-Host.ps1` does the same (`-HostExe`, `-LauncherExe` still accepted).
- **Console apps show their open windows** (backlog bug "Windows PowerShell app shows no open windows"). Two causes, both
  confirmed on the work PC: the app provider gave each window to the *first* app (by name) sharing any of its IDs, and
  Visual Studio's "Debuggable Package Manager" shortcut (`powershell.exe` with a script) sorts before "Windows PowerShell"
  (the same for the Store PowerShell, whose family name adds `powershell`); and with Windows Terminal as the default
  terminal, a shell's window belongs to `WindowsTerminal`. Now `AppMatcher` (new `AppMatcher.cs`) picks the best app
  (AUMID, same exe path, no shortcut arguments, exe-name match), from an ID → apps index built once per app list, and
  `TerminalShells` reads the shell from a Terminal window's title, so the window counts for Terminal and that shell.
  `ShellIndex` reads `System.Link.Arguments` (`AppEntry.HasArguments`) and maps the Store PowerShell to `pwsh`; window
  aliases (`WindowSearchProvider.AliasTarget`) use the same pick, and a pending `@N` launch also matches a Terminal
  window by its shell. Tests in `ProviderTests.cs`. Classic consoles needed no process-tree walk: Windows reports a
  console window's client process, so GlazeWM already says `powershell`. Checked live on the work PC through the pipe
  with throwaway windows (a classic console, Terminal tabs of Windows PowerShell and cmd, the Store PowerShell): Windows
  PowerShell `● · 2 open`, Command Prompt and the Store PowerShell `● · 1 open`, Terminal `3 open`, the Visual Studio
  shortcuts none. Not done: shells in Terminal tabs other than the
  active one, and shells whose prompt sets its own title.
- **Plugin searches can join a built-in scope** (the coordinator's decision on the user's behalf: the extension's tabs
  belong with the other tabs). A push search that declares `scope: "tabs"` shows in `^` and the Browser tabs section in
  All, follows that section's size, order and switch, ranks like the built-in tab rows, and has no chip, prefix or
  section of its own (`PluginScopeMember` in `PluginSearchProvider.cs`, built by `PluginHost.RebuildProviders`; the parser
  accepts only `tabs`, and only for push searches). Settings › Plugins marks such a search "in tabs" with no size or prefix
  of its own, and Settings › Search leaves it out of the section order. Tests in `PluginTests.cs`.
- **Browser extension support: tab pictures in the preview, the relay, superseding** (user request: "will it be possible
  for us to do browser tab preview as well", then "switch to the tab, take the screenshot… show a static image"; the
  extension is in the plugins repository's `browser/`). Checked first in an isolated Edge profile: an unpacked
  extension and a per-user native messaging host work under the work PC's policies; `captureVisibleTab` on a window
  GlazeWM has cloaked returns only its last frame, and switching to a background tab there can't be captured at all
  ("image readback failed"), so pictures are taken while a tab is in view, and on hover only for windows on screen.
  Protocol additions (version 1, additive; `plugins.md` Previews and Browser extension relay): the item's `preview`
  hint, the `preview` request, `supersedes`. New `BrowserBridge.cs` (`App.OnStartup` hands a `chrome-extension://` launch
  to it). `PluginProtocol.cs` (`PluginPreview`, `ParsePreviewReply`, `Supersedes`), `PluginHost.cs` (`PreviewAsync`,
  `SupersededProcesses`), `PluginSearchProvider.cs` (`PreviewPicture` per item), `WindowPreview.cs` (`ForPlugin` with a
  picture), `BrowserTabSearchProvider.cs` and `App.Composition.cs` (superseded processes left out). Tests: new
  `BrowserBridgeTests.cs`; `PluginTests.cs`, `WindowPreviewTests.cs`, `BrowserTabTests.cs`. On the
  `feature/browser-preview` branch; not merged or deployed.
- **Power throttling off at start** (with the GlazeIndex fix, see indexer.md). Started by GlazeWM, the launcher counts as
  part of GlazeWM, so while it's hidden Windows ran it under EcoQoS (on a hybrid CPU: efficient cores at a low clock).
  Measured on the work PC through the pipe's `reindex`, the same running launcher switched from outside: automatic
  402–1157 ms (medians of two rounds about 600 and 430), power throttling off 324–504 ms (medians about 380 and 375). New
  `ProcessQos.cs`: `FullSpeed` turns power throttling off (`SetProcessInformation(ProcessPowerThrottling)`) and raises an
  inherited idle or below-normal priority class; `App.OnStartup` calls it once in the resident instance and logs
  `quality of service: …`. Test: `ProcessQosTests` (reads the state back); all 1252 pass. The Zebar collector keeps the
  default on purpose: a once-a-second sampler is what EcoQoS is for. Deployed on the work PC (`--quit`, copy, started
  through GlazeWM); `launcher.log` says `quality of service: power throttling off`.
- **Fixed: apps that minimize to the tray were missing from results** (backlog bug "Minimized apps sometimes missing").
  Reproduced with a throwaway window: GlazeWM keeps **minimized** windows in its tree (state `minimized`, under their
  workspace), so those were listed already; a window its app **hides** (`SW_HIDE`, what Signal, Discord, Teams and other
  tray apps do) is dropped from the tree, so the window list lost it and its app looked closed. `SW_SHOW`/`SW_RESTORE` on
  the hidden window makes GlazeWM manage it again. Picking a process's "main" hidden window by its style isn't safe: tray
  apps here (Greenshot, OneDrive, CopyQ, PowerToys, Citrix) each keep several hidden, titled message windows. So the
  launcher now remembers the windows GlazeWM managed that leave its tree while still existing hidden (new
  `HiddenWindows.cs`, fed by the snapshots GlazeWM's events already trigger). Window results list them (`hidden` badge,
  Show window on Enter); an app whose only window is hidden shows `● hidden` and Enter shows the window
  (`ActionKits.App`, `ActionKits.HiddenWindow` in `ResultActions.cs`, `Actions.ShowHiddenWindow`); minimized windows' badge
  says `ws N · minimized`. `SearchProviders.cs`, `App.Composition.cs`, `Native.cs` (`SW_SHOW`). Tests:
  `HiddenWindowTests.cs`. Not covered: windows hidden before the launcher started (see Known issues). The restart/cloak
  cause from the backlog note wasn't seen (no shell-cloaked unmanaged window but those Windows cloaks itself). Deployed
  and checked live through the pipe with throwaway windows (Known issues).
- **Screenshots of background tabs in the preview** (user request, extension-free tab work item 2). Built on the shared
  picture preview (cherry-picked from the browser extension work: `PreviewTarget.Picture`, `PreviewPicture`,
  `PreviewImage`, `PreviewWindow.ShowPicture`). New `TabCaptures.cs` (`TabCaptures`, `PrintWindowCapturer`): each
  browser window's front tab captured with `PrintWindow(PW_RENDERFULLCONTENT)` when the launcher opens and when focus
  leaves a browser window, in memory only (40 pictures, 8 MB, 2 h; least recently used first), never private windows; a
  background tab with a picture previews it, "Edge · captured 4 min ago". `BrowserTabSearchProvider.cs` (`captures`),
  `WindowPreview.cs` (`ForTab` takes a picture), `App.Composition.cs` (the focus trigger, the setting), `Settings.cs`
  (`preview.tabCaptures`, on), Settings › General row. UI Automation tab-selection events were not used (they turn on
  Chromium's page accessibility and slow it). Tests: `TabCaptureTests.cs`. Checked the real capturer on the Edge window
  here (720×387, 33 KB). Not deployed.
- **Favorites in Recent** (user request, extension-free tab work item 4; backlog "Favorites in Recent"). New setting
  `home.favorites` (off by default, so the home screen stays as it was; Settings › General, "Favorites in Recent"): on,
  favorites you've opened compete for the Recent rows by frecency like apps and commands (`FavoriteSearchProvider.Search`
  yields those in `context.Recents` on the home screen). Tabs stay out of Recent (counted per browser; gone once closed).
  Test in `FavoriteTests.cs`. Not deployed.
- **URLs of background tabs from History** (user request, extension-free tab work item 1). New `BrowserTabUrls.cs`
  (`TabUrls`, `InferredUrl`): the newest page with the tab's exact title in its window's profile (every profile when
  unknown); 2–3 pages share the title → shown with ` ?`, 4+ → none; never private windows or browser pages.
  `BrowserTabSearchProvider.cs`: `≈ example.com/page` in the subtitle, URL matching (−70), page aliases, `Changed` when
  guesses arrive. `ResultActions.cs`: Copy URL on tab rows (also active tabs with a read URL). One History copy shared with
  favorites (`FavoriteHistory.Copies`, `DatabaseCopies.ReadGate`, `Clear(deleteCopies)`), deleted once both settings are
  off (`App.Composition.cs`). New setting `browserTabs.inferUrls` (on) with a Settings › Search row. Tests: `TabUrlTests.cs`,
  `BrowserTabTests.cs`. Checked against the live Edge window here (3 tabs: 1 unique, 1 ambiguous, 1 none). Not deployed.
- **Browser profiles per window, and private windows** (user request, extension-free tab work item 3; backlog "A window
  of the favorite's own profile"). New `BrowserWindowProfile.cs` (`WindowProfile`, `BrowserWindowProfiles.Identify`):
  a window's profile from its title or accessible name, else its profile button; InPrivate / Incognito windows.
  `BrowserTabReader.cs`: `ProfileOf`, the profile on each `BrowserTab`, remembered per window. `BrowserData.cs`:
  `BrowserProfileFolder.FromInfo` / `AllNames` (Edge's `shortcut_name`: "Work" instead of "Profile 1").
  `BrowserTabSearchProvider.cs`: rows name the profile or private window. `FavoriteSearchProvider.cs`: `NewTabTarget`
  (a window of the favorite's profile, else unknown, else a new window), `OtherProfile` in `FavoriteStatus` and `Find`.
  `IBrowserTabControl.ProfileOf` (default: unknown). Tests: `BrowserWindowProfileTests.cs`, `FavoriteTests.cs`,
  `BrowserTabTests.cs`. Not deployed; see Known issues.
- **Clipboard: Paste as plain text no longer strips the entry's formatting** (found in the live check). The plain text
  the launcher puts on the clipboard came back through its own listener as a new plain copy of the same text, and "the
  newest copy wins" dropped the entry's HTML and RTF, so the next Enter pasted plain. `ClipboardListener.cs` marks the
  launcher's own copies (`ClipboardCapture.FromLauncher`); `ClipboardStore.AddText(keepFormats)` moves the formats to
  the bumped row instead. Test added to `ClipboardHistoryTests.cs`.
- **Tests: each test run gets its own data folder; clipboard image files a delete couldn't remove are retried.**
  `Over_the_size_cap_the_oldest_unpinned_entries_go` failed now and then with `DirectoryNotFoundException` on its
  `clipboard-images` folder. Cause: every test run used `%TEMP%\GlazeLauncher.Tests` and emptied it at start and exit, so
  a run from another checkout at the same time deleted this run's folders mid-test (the open database survived, the
  images folder didn't). `TestData.cs`: `%TEMP%\GlazeLauncher.TestRuns\run-<pid>` per run (a new root, which older
  checkouts don't touch), dead runs' folders deleted at start; `IndexStarterTests` uses it too. 15 runs in a row pass
  while another checkout tests. Found on the way: an image file another program held (an antivirus scan) stayed on disk
  forever after its entry went. `ClipboardStore.cs` now retries it after the transaction (about 0.2 s) and sweeps files
  no row refers to when the history opens (`RetryUndeletedFiles`, `SweepOrphanImages`). Test in `ClipboardHistoryTests.cs`.
- **Clipboard: paste as plain text** (user request, the last of the three clipboard items; backlog "Paste as plain text /
  with another key", its plain-text part). A Rich entry gets "Paste as plain text" (Ctrl+Shift+Enter, free in the
  clipboard scope: it used to fall through to Copy only) and "Copy as plain text"; `clipboard.pastePlainByDefault` (off)
  swaps Enter with it ("Paste with formatting"). `ClipboardSearchProvider.cs` (`ActionsFor`, `SetClipboard(plain)`),
  `ClipboardHistory.Options`, `Settings.cs`, Settings › Clipboard's check box. Test: 1 in `ClipboardHistoryTests.cs`.
- **Clipboard: preview pane** (user request, the second of the last three clipboard items; backlog "Preview pane"). The
  selected clipboard entry shows in the window preview's frame and place: the start of long text with a line count
  (monospace for code), the image larger, the files, a rich entry's RTF as a page (HTML only as plain text with a note).
  New `ClipboardPreview.cs`. `WindowPreview.cs`: `IPreviewSubject` (`PreviewTiming` compares with `Equals`).
  `PreviewWindow.cs`: `ShowContent` and the content view. `MainWindow.Preview.cs`: content loaded off the UI thread.
  `Search.cs`: `ResultItem.ContentPreview`. `ClipboardSearchProvider.cs` sets it. `ClipboardHistory.TextHead` /
  `ClipboardStore.BodyHead` (the first 20,000 characters), `ClipboardImages.LoadFile`. `Settings.cs`: `preview.clipboard`,
  and its check box under Settings › General › Window preview. User decisions: reuse the window preview; RTF rendered by
  WPF's own reader, HTML never rendered (a safe HTML renderer is a backlog idea); its own switch. Tests: 9 in
  `ClipboardHistoryTests.cs`. The WPF view isn't checked by hand yet (see Known issues).
- **Clipboard: rich text and HTML** (user request, the first of the last three clipboard items; backlog "Rich text and
  HTML"). A text copy's `HTML Format` and `Rich Text Format` are kept with it and pasted back with it. New `RichText.cs`
  (formats, CF_HTML offsets, the wrapper-only check, Brotli). `ClipboardStore.cs`: schema version 2, table
  `entry_formats` (a separate table, so existing rows keep their layout; version 1 databases get it added with every row
  kept), the formats replaced on a repeat, counted in `bytes`, removed with their entry, the `Rich` flags read from its
  index. `ClipboardListener.cs`: reads on a reader thread of its own (`OpenClipboard(NULL)`), so Office's slow rendering
  of a big selection can't freeze the launcher, plus the two formats. `ClipboardHistory.cs` (`ClipboardEntry.Rich`,
  `ClipboardCapture.Html` / `Rtf`, `Formats`), `ClipboardPaster.cs` (`IClipboardWriter.SetRich`), `ClipboardSearchProvider.cs`
  (paste with the formats, the Rich badge), `Settings.cs` (`clipboard.richText`), Settings › Clipboard (its check box).
  User decisions: 8 MB per format before compression; HTML that only wraps the text isn't kept; the newest copy's
  formatting wins; a reader thread. Tests: 13 in `ClipboardHistoryTests.cs`. Not checked by hand yet (see Known issues).
- **Typed paths: two fixes from the live check.** A window titled `C:\windows\system32\cmd.exe` was the top hit for
  `C:\Win`, above the Windows folder: completions that start with the typed name now rank in the top tier
  (`PathSearchProvider.cs`). The hidden `My Documents` junction showed for `~\Doc` as a substring match: hidden items now
  show only when the typed part starts their name. Test in `PathAndEnvTests.cs`. Deployed.
- **Paths and environment variables** (user request; the next launcher feature done one at a time; backlog "Paths and
  environment variables"). Built on a branch, rebased onto the window preview and deployed. New `TypedPath.cs` (Win+R-style
  path text: drive, UNC, `~`, `.\`/`..\`, `%VAR%`; pasted forms: quotes, doubled backslashes, `/`; `SplitScoped` for `~ words` / `%VAR% words`), `PathChildren.cs` (a
  folder's items in the background: GlazeIndex `children`, else a direct read, network on its own thread),
  `EnvironmentTable.cs` (process and registry variables merged, refreshed on open; `EnvSecrets`; `ShellFolders`),
  `PathSearchProvider.cs` (`PathRows`, `PathSearchProvider`, `EnvSearchProvider`, `EnvActions`). `Search.cs`:
  `ResultKind.Path` / `Env`, `SearchScope.Env` (`%`, after Files), the Paths section first and the Environment variables
  section after Files, `ResultItem.CompletePath`. `Settings.cs`: switches `paths` / `env`, sizes `paths` 6 / `env` 0, section
  keys. `FileSearchProvider.cs`: `Item` takes `browsable` / `completePath`; folder searches (`%appdata% code`) aren't sent
  to the whole index. `FolderBrowser.cs`: `TypedPaths` (a path in the browse filter). `MainWindow`: → on `CompletePath`,
  `.\` typed in All (the `.` chip gives way), footer "→ list it". `Actions.CopyPrivateText` (clipboard-history-private copy).
  `KnownFolder.PathOf`. Settings › Search: "Typed paths" and "Environment variables" rows. User decisions: `%` is its own
  chip; network folders are listed directly in the background and → completes them; `.\` from the Explorer folder in
  front, else the profile; `%VAR% words` narrows file search; the secret rule as proposed (fixed); all the proposed
  folders. Tests: new `PathAndEnvTests.cs`; the chip, scope, footer, section order and clamping tests updated on purpose.
  Unchecked by hand: see Known issues.
- **Window preview: two fixes from the live check.** The caption (title, program, note) was centred vertically behind
  the thumbnail (its panel had a fixed height and no top alignment); it's at the top now. A minimized window showed no
  preview: its window and frame rectangles are the minimized stub's, so the crop came out tiny; a minimized window now
  shows DWM's whole source (`PreviewWindow.SourceRect`). Deployed; checked live (see Known issues).
- **Window preview beside the launcher** (user request: "a preview of the window we are on, like … alt+tab … a small
  preview to the side of the launcher"). New `WindowPreview.cs` (`PreviewTarget`, `PreviewTargets`, `PreviewFit`,
  `PreviewTiming`), `PreviewWindow.cs` (the WPF window with the DWM thumbnail: `DwmRegisterThumbnail`,
  `DwmUpdateThumbnailProperties`, the source cropped to `DWMWA_EXTENDED_FRAME_BOUNDS`; owned by the launcher, topmost,
  `WS_EX_NOACTIVATE | TRANSPARENT | TOOLWINDOW`, the chamfered frame) and   `MainWindow.Preview.cs` (follows `Results.SelectionChanged` and the `#` action list through a `DispatcherTimer`, hides
    with the launcher, placed again when the launcher moves or its HWND resizes). `ResultItem.Preview`, set by the window, browser tab, Explorer tab, app, favorite (new
  `FavoriteStatus.Active`), front-window and plugin providers. `preview.enabled` / `width` / `position` in `Settings.cs`
  and Settings › General › Window preview. User decisions: on by default; right, else left, else below; 360 DIPs; a
  background tab shows its window with a note; a running app shows one window (the one Enter focuses: the user chose
  "the most recent window", and this is that window unless it's the one in front, which Enter cycles away from) with
  "1 of N"; the first preview after 150 ms. Feasibility probe first (see Known issues). Tests: `WindowPreviewTests.cs`
  (15) and one in `FavoriteTests.cs`; all 1107 pass.
- **Provider order in All** (user request; backlog "Search page: provider order and editable scope prefixes", the order
  half). New setting `search.sectionOrder` and `SectionOrder` (`Clean`, `Resolve`) in `Settings.cs`; `SearchEngine.Search`
  places the built-in and plugin sections in one loop over the resolved order (`SearchEngine.Sections` now carries each
  section's key and is internal); `IScopedProvider.Key` ("plugin id:search id", already on `PluginSearchProvider`).
  Settings › Search › Order in All (`SettingsWindow.Search.cs`, `.xaml`; refreshed with the plugin rows). User decisions:
  only the sections move (not the top hit, not the scope chips; the calculator stays pinned on top); new plugin searches
  go at the end, remembered as `plugin:<plugin id>:<search id>`; Move up / down, Alt+↑ / ↓ and Reset to default, no
  drag; editable scope prefixes left for later (still in the backlog). Tests in `SearchOptionsTests`. Not deployed yet;
  the Settings list is unchecked by hand.
- **Actions on the window in front, and Explorer in front** (user request; the next launcher feature done one at a time;
  covers the backlog's "Explorer in front"). New `FrontWindow.cs` (`FrontWindowSource`, `FrontWindow`, `ExplorerContext`,
  `IWindowFacts`, `FrontWindowSearchProvider`); `ActionKits.FrontWindow` and its Explorer and Move to monitor rows in
  `ResultActions.cs`; `Actions.ToggleFloating`, `ToggleFullscreen`, `Minimize`, `SetShownOnTop`, `OpenInVsCode`
  (`FindVsCode`: per-user or machine install, else `code.cmd` on PATH), and `CloseWindow` falls back to `WM_CLOSE` for a
  window without a GlazeWM ID; `ExplorerTabs.ReadFrontAsync`; `WmWindow.ShownOnTop` (GlazeWM's `state.shownOnTop`);
  `Native.WindowText`; `MainWindow`: the capture in `ShowLauncher`, `#` in `QueryBox_TextChanged`, `OpenFrontActions` /
  `OpenActionsFor`, Enter on an `OpensActions` row, the list rebuilt when Explorer's selection arrives;
  `WorkspaceManager.MoveToSlot(slot, window)` and `App.MoveSlot` (Alt+Shift+N and `ws:move:N` while open); `#` added to
  `PluginParser.TakenPrefixes` (`plugins.md`), the home footer and the Keys list; `frontWindow.enabled` / `homeRow` in
  `Settings.cs` and Settings › General › The window in front. GlazeWM 3.10.1's `command --id <window>` was checked in its
  source to take `move`, `close`, `toggle-floating`, `toggle-fullscreen`, `set-minimized` and `set-floating
  --shown-on-top=…` for any window, so nothing gives focus back first. User decisions: all of general + Explorer folder +
  Explorer selection; four entry points (`#`, Alt+Shift+N in the launcher, the `@N` row, a home row off by default); `#`
  as the prefix; every extra offered (floating, fullscreen, minimize, keep on top, move to monitor, copy title and exe
  path, duplicate folder, VS Code, the selection rows); ↵ follows a moved window, Shift+↵ stays. Found live: GlazeWM
  3.10.1 keeps a window on top (`WS_EX_TOPMOST`) after `set-floating --shown-on-top=true` but its state still says
  `shownOnTop: false`, so the front window also records `WS_EX_TOPMOST` (`Native.IsTopmost`) and a floating topmost
  window gets "Stop keeping on top". Checked live on the work PC through the pipe, on a Notepad and an Explorer window
  opened for the test through GlazeWM (only those; each step checked that the test window was the OS foreground first):
  the `#` list (Notepad: Move to workspace ›, Move to monitor ›, the toggles, copy rows, the administrator rows, Close, End
  task; no Open file location for its packaged exe), `ws:move:5` with the launcher open moved it 28 → 25 and followed,
  `#8` ↵ moved it back to 28, `@4` ↓ Shift+↵ moved it to 24 and stayed on 28, `#float` and Toggle floating (tiling ↔
  floating), Keep on top and Stop keeping on top (`WS_EX_TOPMOST` on and off), the Explorer list with one file selected
  (Copy selected path, Open with ›, the VS Code rows, Open shell here ›, Copy folder path, Duplicate this folder), Copy
  selected path (the clipboard had the file's path), and Close window on both. Tests: `FrontWindowTests.cs` (15); all 1087
  pass.
- **Open another as administrator / Restart as administrator on window results** (user request; the next launcher
  feature done one at a time). New `WindowElevation.cs` (decision rules, Open another, Restart, the restart request, the
  elevated `RestartHelper`, `CommandLine`, and `Win32Elevation` behind two seams); `Actions.Elevation`;
  `ActionKits.Window` adds the two rows; `WindowSearchProvider` adds `· administrator` to elevated windows' subtitles;
  `App.OnStartup` runs the helper for `--restart-elevated` before any instance check; `TrayIcon.Notify` (a warning
  notification) for a restart that didn't happen; `windowActions.runAsAdmin` / `restartTimeoutSeconds` in `Settings.cs`
  and on Settings › General › Window results; plugin `window` built-ins `window.runAsAdmin` and `window.restartAsAdmin`
  (`plugins.md`). User decisions: UAC first through an elevated helper (a declined prompt closes nothing), multi-window
  processes allowed with the window count in the confirm, arguments kept for both and never logged, on by default with a
  switch, a tray notification for a restart that didn't happen. App results already had Run as administrator (unchanged).
  Tests: `WindowElevationTests.cs` (33). Not checked by hand (needs administrator rights): see Known issues.
- **Aliases for every kind of result** (user request; the third launcher feature done one at a time). Every provider can
  take and show aliases through one mechanism: a result sets `ResultItem.AliasKey` (and `AliasTitle`), and
  `SearchEngine.ActionsFor` adds Add alias… / Aliases › (`MainWindow` builds action lists through it); a provider
  implements `IAliasTargets` (`Aliases.cs`) to describe its targets, add rows for alias hits its search wouldn't return,
  and hear of new aliases. The engine also asks a kind kept out of All (Keys, Clipboard) for its alias rows and drops an
  alias row whose id Search already returned. `App.DescribeTarget` and the Aliases page's `KindOf` are gone (the providers
  and `AliasKinds` say it). New kinds, behind `aliasesEverywhere` (on): files and folders (`FileSearchProvider`, `path:`,
  existence through `PathExistence`), Explorer tabs (their folder's `path:`), pages (`BrowserTabSearchProvider`, `url:`; a
  "Page · not open" row opens it; addresses read while a page alias exists), windows (`WindowSearchProvider`: the app's
  key or `win:<process>`), clipboard entries (`clip:<id>`: pinned on add, removed with the entry) and keys
  (`KeySearchProvider`, `key:…`). Storage unchanged (alias → one target in `settings.json`), so existing aliases kept
  their keys with no migration. Settings › Aliases: the switch, a Filter box, kinds for every prefix, not found / off
  marks, Remove not found (only kinds where that means gone), a recheck 2 s after showing; new `>` command **Aliases**
  (`aliases` internal command, opens the page). `PluginServices` lost its unused `AliasBook`; the Windows Settings
  provider lets an alias find a Start-menu tool in All. User decisions: every recommendation (keys per kind as above;
  aliases find hidden kinds in All but not switched-off providers; one target per alias; stale aliases kept and marked;
  the list in Settings plus a command), and the new kinds behind a setting. Tests: new cases in `AliasTests.cs`,
  `ClipboardHistoryTests.cs`, `KeyCatalogTests.cs`; provider tests no longer expect "Add alias…" in a provider's own
  actions (the engine adds it); the command list gained "Aliases" (1039 in all). Deployed and checked live with test
  aliases (Known issues lists what's left).
- **Calculator (`=`)** (user request; the second of the launcher features done one at a time). New `Calculator.cs` (a
  recursive-descent evaluator over a span: no `eval`, scripting engine, `DataTable.Compute` or package; `decimal` with a
  `double` fallback on overflow, for tiny results and for functions; formatting to 15 significant digits, grouping, hex,
  binary and byte units; the All pre-check) and `CalculatorSearchProvider.cs` (one pinned row: the result, or an inert
  error row in `=`; `ans`; Copy result on Enter, Paste into the previous window on Ctrl+Enter through `ClipboardPaster`,
  Copy expression, Copy as hex, Copy as binary). `Search.cs`: `ResultKind.Calculation`, `SearchScope.Calculator` with the
  `=` chip, placeholder and footer legend (the Keys cheat sheet lists it from the scope table), and no "Try *…" row when a
  pinned row answers the query. `Settings.cs`: `search.providers.calculator` (on) and `search.sectionSizes.calculator`
  (1; 0 = only after `=`). Settings › Search: a "Calculator" row (rows 0–1). `PluginProtocol.cs`: `=` moved from the
  reserved prefixes to the launcher's own. `MainWindow.Search.cs`: no `* any order` hint on the calculator's row.
  `App.Composition.cs`: the provider. User decisions: `%` both ways (remainder between operands, percent after a number,
  `x% of y`, `a + b%`); radians with `°`/`deg`; a pinned row in All for clear math; Enter copies and closes, Ctrl+Enter
  pastes; `,` only in strict thousands groups and not inside function arguments, `_` anywhere, `.` always the decimal
  point; extras `ans`, implicit multiplication, `in hex/bin/dec`, byte units (1024-based). Not included: factorial,
  octal. Found live: a second `=` typed in the `=` scope was an error, so a leading or trailing `=` is now ignored. Tests:
  new `CalculatorTests.cs` (about 200 cases); the scope, prefix, footer and section-size tests updated on purpose (1024
  in all). Deployed and checked live (Known issues lists what's left).
- **Windows Settings pages (`$`)** (user request; first of the launcher features done one at a time). New
  `SettingsPages.cs` (the curated table: 122 Settings pages and 31 classic tools, each with min/max build, later titles by
  build, Windows 10 and 11 categories, keywords; Control Panel canonical names, admin and Start-menu flags for tools),
  `SettingsCatalog.cs` (which pages show: build, the `ms-settings:` names read from the Settings app's binaries with a
  sanity fallback, battery, tool files, NoControlPanel / SettingsPageVisibility / DisallowCpl / RestrictCpl; the real
  reads and the ShellExecute opener) and `SettingsPageSearchProvider.cs`. `Search.cs`: `ResultKind.Setting`,
  `SearchScope.Settings` with the `$` chip, placeholder and footer legend, a "Settings" section after Commands.
  `Settings.cs`: `search.providers.settingsPages` (on) and `search.sectionSizes.settings` (3). Settings › Search: a
  "Windows Settings" row. `App.Composition.cs`: the provider, and alias names (`set:<id>`; "setting" on the Aliases page,
  `SettingsWindow.Aliases.cs`). `PluginProtocol.cs`: `$` moved from the reserved to the launcher's own prefixes (still taken). The
  Keys cheat sheet lists `$` from the scope table. User decisions: 3 rows in All; the binary scan as a second filter;
  admin-only tools included (Enter elevates); the common Privacy pages only. Sources: Microsoft Learn's "Launch the
  Windows Settings app", cross-checked against PowerToys Run's Windows settings list and this PC's Settings app. Tests:
  new `SettingsPageTests.cs`; the scope, prefix, footer and section-size tests updated on purpose (820 in all).
  Deployed and checked live (Known issues lists what's left).
- **Query-mode plugins get the text as typed** (the backlog's "Plugin `query` arrives lower-cased"; the user chose to fix
  the launcher, not the spec). `SearchEngine.Search` lower-cased the query before any provider saw it, so a plugin got
  `getuser` for `GetUser`. `SearchContext.TypedText` now keeps the text before lower-casing (still without the scope
  prefix, the loose `*` and an `@N` token), and `PluginSearchProvider` sends that as `query`; the launcher's own
  matching, push-mode plugins and the built-in providers still use the lower-case text. Files: `Search.cs`,
  `SearchProviders.cs`, `PluginSearchProvider.cs`. Test: one more in `PluginTests.cs` (`GetUser` → `GetUser`,
  `*base TFS` → `base TFS` with `loose`).
- **Present mode: the display to use, and a longer fade** (user request: they share a single screen in meetings). New
  `Displays.cs` (the connected displays with their device paths and EDID names, labels, positions, `Resolve`,
  `RippleShows`). `presentMode.display` (`focus`, the default and the earlier behaviour; `primary`; or a monitor's device
  path, with `displayName` for the page) and `presentMode.keepUntilNextKey` (off by default); `idleSeconds` now goes up to
  60 (default still 3). `PresentMode.cs` places the overlay and the badge on the chosen display, lists the displays again
  after a display change, and shows ripples only on the chosen display (clicks elsewhere would ring on a screen nobody
  watches). A missing display follows focus and the page says so. Matching is by device path only: two monitors of the
  same model share a hardware ID, so a model fallback could pick the wrong one (this PC has two HP E27 G5s). The settings
  page lists Follow focus, Primary display and each display with its position. Tests: 12 more in `PresentModeTests.cs`.
- **Present mode** (user request: show the keys pressed during a demo, with their descriptions from the real GlazeWM
  config and the launcher's keys, rolling like film credits, ×N for repeats; plus the user's chosen extras: keycaps
  with a source tag, the outcome, common Windows shortcuts, a click ripple, a PRESENTING badge). New `PresentKeys.cs`
  (chords, the catalog and its order, the privacy filter), `PresentInput.cs` (`KeyTracker`; `InputHooks`: low-level
  keyboard and mouse hooks on their own thread, only while on, the hook procedures only post), `PresentLines.cs`
  (`LineQueue`, `OutcomeTracker`), `PresentOverlay.cs` (click-through overlay windows, the cards, roll, badge,
  ripples), `PresentMode.cs` (the controller), `SettingsWindow.Present.cs` and a Present mode page in
  `SettingsWindow.xaml`. `Settings.cs`: `presentMode` (position, size, idleSeconds, maxLines, windowsShortcuts,
  clickRipple, outcome; no on/off: it always starts off). `TrayIcon.cs`: a checked "Present mode" item and the tooltip.
  `App.xaml.cs`: `--present` and the pipe's `present:on|off|key:|click:`. `App.Composition.cs`: `StartPresentMode`.
  `GlazeClient.cs`: `SnapshotRefreshed`. `MainWindow`: `ResultRun` (what Enter ran). The user's choices: no hotkey and
  no `>` command (tray and settings only); navigation keys only inside the launcher (not Bksp, ←, →); synthetic keys
  ignored; Enter's outcome named only for apps, windows (the app), commands, keys and workspaces. A binding mode's keys
  replace GlazeWM's normal ones while it's on, as GlazeWM does. The bottom position leaves room for an auto-hiding
  taskbar (found live: it popped up over the newest line). Live checks and what's left to check by hand are in Known
  issues. Tests: `PresentModeTests.cs` (60).
- **Clipboard history: a SQLite store with images, files, pins and a size limit** (user request: persistent, long
  history, images, a limit in MB/GB with oldest-first removal, manual clear, fast search). New `ClipboardStore.cs`
  (`clipboard.db`: WAL, incremental auto-vacuum, small columns before the text, a SHA-256 per distinct content, a
  contentless FTS5 trigram index; PNG files in `clipboard-images\` named by hash; `PrivateAcl`), `ClipboardImages.cs`
  (decode `PNG` / `CF_DIB`, pixel hash, PNG, 64 px thumbnail, all on the writer thread), `ClipboardListener.cs` and
  `ClipboardPaster.cs` (split out of `ClipboardHistory.cs`; the listener now also reads `CF_HDROP` and image bytes and
  checks `excludedApps`; the paster sets images (bitmap + `PNG`) and file lists), `SettingsWindow.Clipboard.cs` (a new
  Clipboard page; the section left the Search page). `ClipboardHistory.cs` rewritten: one writer thread with batched
  transactions, the newest 2,000 entries (+ pinned) in memory with their first 8 KB, background full-text search for the
  rest (`Older`, `Changed` when hits arrive), the older `clipboard.dat` imported once and deleted. `ClipboardSearchProvider.cs`:
  image and file rows (thumbnail, `Image 1920×1080`, `report.txt + 2 more`), Pin / Unpin and the Pinned badge (pinned
  first in an empty `"`), pasting reads long text and images from disk; `ClipboardCommandProvider`: clear the last hour,
  the last day or all (pinned entries stay). `Settings.cs`: `clipboard.keepAfterRestart`, `maxSizeMB` (1024), `keepEntries`,
  `keepDays` (0 = no limit), `images`, `files`, `excludedApps`; the old `persist`, `maxEntries` and `maxAgeDays` are dropped
  (user decision: new keys, new defaults). User decisions: SQLite in the data folder, no new packages, persistent by default,
  readable but this account only (no encryption), 1 GB, pinned entries never removed, password managers excluded by default,
  1–2 letter queries search only the cache, a copy with text and an image keeps the text. Checked on this PC: the bundled
  SQLite is 3.53.4 with FTS5 and the trigram tokenizer. Speed: see How it works, Clipboard history speed (100,000 texts and
  2,000 images: startup 26–31 ms, adding 0.3 ms p50, a keystroke 6 ms p95 on the UI thread, the index part 6 ms p50 / 75 ms
  p95 in the background). Installer: the prompt says "Enable clipboard history (kept on this PC, up to 1 GB)" (still no by
  default) and no longer writes `clipboard.persist`. Tests: `ClipboardHistoryTests.cs` rewritten (23), new
  `ClipboardPerfTests.cs`; all 718 pass. Deployed on the work PC (`--quit`, copy, started through GlazeWM) and checked live
  with synthetic text, a generated 120×80 image (`CF_DIB`) and a temp file: all three stored (the image as a 585-byte PNG,
  the database's access list this account, SYSTEM and Administrators), the empty `"` list with the thumbnail, `"image 120x80`
  and `"alpha 7f3c` found, Ctrl+K shows Pin and the three clears, Enter pasted the text and the image into a test
  RichTextBox and the file into an Explorer folder (a real copy), pasting the image again didn't add a second one, the
  history survived a restart (3 entries, 44 ms), the Clipboard settings page renders with the space in use, Ctrl+Delete
  removed all three and the image file. Not checked: a real screenshot and a browser image, a long session reaching the
  limit, the settings page with the mouse (see the backlog's Check by hand).
- **Loose mode made visible** (user request after a `*ds` screenshot showed no sign of it). `MainWindow.xaml`: a `loose`
  chip next to the `ws` chip (`MainWindow.Search.cs` `UpdateLooseChip`). `Search.cs`: the All placeholder is "Apps,
  windows, files…   * any order   @3 → ws 3" (fits at 560 px); `Scopes.ShownPlaceholder` adds `* any order` to the
  scopes where it changes matching; the engine adds the "Try *… for a looser search" row (`ResultItem.LooseSuggestion`,
  `SuggestsLoose`: 2+ words, not loose, at most `LooseSuggestionMaxResults` = 2 results all below Words; last row;
  only when a provider was searched); `Query.WithLoose`. `MainWindow.Actions.cs` / `Input.cs`: Enter, → and a click apply
  it. The footer adds `* any order` for 2+ words without `*`, and `*` is drawn as a keycap (`SteelControls.cs`). The Keys
  row reads "Loose search: any word order, looser matching". Tests in `RankingTests` and `QueryAndScopeTests`; all 710
  pass. Deployed and checked with snapshots (`*ds`, `tfs base`, `zqxw vbnm` then Enter, `^*base tfs`, the empty box).
  With several hints the footer is cut at the right (`* any order` can push `Ctrl+Tab scope` off), as before for long footers.
- **Fuzzier search: words in order, a loose `*` mode, subtitles and speed** (user request). `Search.cs`: a new tier,
  **words in order** (each query word starts a word of the text, in the typed order: `tfs base` / `tfs repos` →
  "TFS Contoso.Base - Repos"), between a whole-phrase word start and initials, shown in All by every provider; word starts
  now include the capital after an acronym (`TFS|Base`). `Query.Parse` reads a leading **`*`** (not `*.`): words in any
  order and anywhere (a new tier below substring), letter-by-letter title matches in All, words split between title and
  subtitle, 2 more rows per All section; it works after a scope's prefix (`^*base tfs`). Within a tier a title match now
  comes before a subtitle match; known folders match their path. `SearchTerms` splits the query once per keystroke;
  `Fuzzy` no longer copies each text to lower case (the backlog's "Lower-cased search keys"); the engine keeps each
  section's best few instead of sorting every match; `UsageStore.ForWorkspace` looks its key up without a new string.
  Providers (`SearchProviders.cs`, browser tabs, favorites, Explorer tabs, shortcuts, keys, Windows actions, clipboard,
  plugins) use `SearchContext.Match` / `MatchSubtitle` / `MatchAcross` / `Hides`. The file provider sends the text
  without the `*` (`*.zip` unchanged), asks for one more row with it, and marks every word in a file's name. Plugin query
  searches get `"loose": true` (`PluginHost.cs`); `*` is a taken prefix (`PluginProtocol.cs`); the home footer shows
  `* loose` and the Keys list a `*` row (`KeyCatalog.cs`). Found in the live check: `*base tfs` made a weak file the top
  hit (file hits always ranked as substring), so a file hit whose words aren't in the typed order along its path now
  ranks as "any order" (`FileSearchProvider.InTypedOrder`). GlazeIndex ranks the typed order higher (`docs/indexer.md`).
  Tests: `FuzzyTests`, `QueryAndScopeTests`, `RankingTests`, `BrowserTabTests`, `IndexClientTests`, `PluginTests`,
  `SearchOptionsTests` (the footer, changed on purpose), new `SearchPerfTests` (see How it works › Search speed); all
  693 pass. Deployed on the work PC (no supervisor there: `--quit`, copy, started through GlazeWM) and checked over the pipe
  with snapshots: `tfs base` and `tfs repos` give the "TFS Contoso.Base - Repos" favorite as the top hit with each word
  highlighted; `*base tfs` finds it (top hit after the file fix); `^*base tfs` opens the Tabs chip with it first.
### 2026-12-05
- **Added workspace moves to browser and Explorer tab results** in `ResultActions.cs`, `Actions.cs`,
  `BrowserTabSearchProvider.cs`, and `ExplorerTabSearchProvider.cs`. The action follows the containing window and
  selects the original tab. Updated `ActionTests.cs`, `BrowserTabTests.cs`, and `ExplorerTabTests.cs`. Published and
  installed through the supervisor. All 650 tests passed. Both commands also passed live across two monitors in
  Chrome, Edge, and File Explorer.
- **Expanded workspace actions for apps and windows** in `ResultActions.cs` and `Actions.cs`. Running apps gained
  Bring to this workspace and Move to workspace. The Open and Move pickers list all connected monitor groups and
  retain the current monitor's number shortcuts. Added cross-monitor and existing-window cases to `ActionTests.cs`.
  Published and installed through the supervisor. The full suite and the disposable-window smoke test passed.
- **Added the focused-window border for Windows 10** (`FocusBorder.cs`; the `focusBorder` settings in `Settings.cs`;
  `GlazeClient.FocusChanged` from `focus_changed` events; `App.StartFocusBorder` in `App.Composition.cs`; the "Focus border"
  section on Settings › General). GlazeWM's own border is Windows 11 only, so on the Windows 10 1809 guest nothing showed
  which window had focus. Chosen by the user over bundling tacky-borders: no third-party binary, and it follows GlazeWM's
  own focus. A click-through ring right below the focused window, in GlazeWM's border colour. The first version was one
  window shaped by a region (square corners only); at the user's request it became four layered strips with per-pixel
  alpha, so the corners are rounded and anti-aliased (`cornerRadius`, default 8), and the settings page gained the corner
  radius and a colour field (`#rrggbbaa` allowed) next to on/off and the thickness. Then, also at the user's request, one
  border strategy for Windows 10 and 11: `focusBorder.enabled` (default on everywhere) replaced the `auto` / `on` / `off`
  mode, and GlazeWM's own borders were turned off in the live config and the installer template (glazewm.md). Tests:
  `FocusBorderTests.cs` (30).
  Published and installed through the supervisor, and checked live on Windows 11 (Known issues lists what isn't checked
  yet).
- **Added a tray icon** (`TrayIcon.cs`, wired in `App.Composition.cs`; `App.xaml.cs` removes it on Quit and exit), so a
  user who doesn't know the hotkey can find Settings and see that the launcher is running, as with GlazeWM and Zebar.
  Left click opens Settings; the right-click menu has Open launcher, Settings…, Keyboard shortcuts and Quit. Plain Win32
  (no WinForms); the icon is drawn at runtime at the taskbar's size, so no image file was added. Tests:
  `TrayIconTests.cs` (5; 614 in all). Published and installed through the supervisor; the icon is registered. The clicks
  and menu still need a check by hand (Known issues). No setting to hide it: Windows' own taskbar settings do that.
- **Checked air-gapped launcher packaging.** Published x64 self-contained from the local NuGet cache and inspected
  the runtime and native dependencies. Recorded the full and launcher-only bundle design and VM checks in
  `docs/backlog.md`. The user chose Windows 10 1809 as the minimum installer target, matching the launcher's
  declared minimum. Setup seeds launcher settings on first install and replaces the launcher and supervisor
  together on upgrade. The launcher-only bundle passed plan validation.

### 2026-12-04
- **Deployed the office launcher and supervisor at home** from `launcher/publish/` and `supervisor/target/release/`.
  All 609 launcher tests passed. Verified supervised startup, the GlazeWM mode signal and foreground activation.
  Installed the rebuilt VS Code 0.1.1 VSIX (25 tests passed) and verified that it published tabs and recent folders.
- **Imported the office launcher and supervisor changes** in `launcher/`, `launcher.Tests/` and `supervisor/`.
  Release builds passed, and all 609 launcher tests passed using standalone PowerShell 7 for the sample plugin.
  The separate VS Code plugin passed 25 tests and built a 0.1.1 VSIX.
- **Two bug fixes before the handoff** (user decisions after the investigation).
  - **Wrong item on Enter** (reported by the VS Code plugin session): not a timing race. `{app-notes` matched
    `app-notes.txt` and `my-app-notes.txt` equally well (both `Strong`), and on a tie "open windows first" put the tab whose
    window was on another workspace first, so it depended on which workspace the launcher opened on. Now, within a tier, a
    title that starts with the query comes first (`Search.cs`). Also fixed an older race: a provider answering late could
    move the selection off the first row just before Enter; for 300 ms after a new query the selected row is kept
    (`SelectionHold.cs`, `MainWindow.Search.cs`).
  - **Closes right after opening over some windows:** a `Deactivated` while the launcher is still the foreground window
    (once the activation messages settle) is ignored and logged ("deactivated while still in front; staying open"); a
    real focus change still closes it. Every hide is logged with its reason (`hidden (lost focus)`, `hidden (Esc)`,
    `hidden (ran 'Open')`…; `MainWindow.xaml.cs`, call sites).
  - Tests: `SelectionTests.cs`. Checked live: three quick `{app-notes` + Enter runs picked `app-notes` with the other tab's
    window on another workspace; `{notes` still ranks the other-workspace window first; opening over a WinForms dialog
    window logged the spurious deactivation and stayed open, and a GlazeWM focus change closed it.
- **Window references: `titleSegment` and `titleSeparator`** (user-approved, from the VS Code plugin's work): a plugin item's
  window could match the wrong VS Code window (`app` inside `my-app - Visual Studio Code`). The new optional fields match a
  whole part of the title split on the separator (default `" - "`). Additive; older launchers ignore them, so plugins also
  send a `titleContains`. `PluginProtocol.cs` (`WindowRef`, `ParseWindow`), `PluginSearchProvider.cs`
  (`PluginWindows.Matches`, so `Resolve` and `FindUnmanaged` both use it), `plugins.md`, tests in `PluginTests.cs`.
- **The scope chip row scrolls when the chips don't fit** (user request: with the VS Code plugin connected, "VS Code
  recent" was cut off). A scrolling row rather than a virtualized list (a few dozen chips at most). `MainWindow.xaml`
  (`ScopeRow`: a `ScrollViewer` with no scrollbar around `ScopeStrip`, and two edge hints), `MainWindow.Scopes.cs` (wheel,
  bring the selected chip into view after layout, hints, paging on a hint click), new `ChipScroll.cs` (the pure offset,
  hint and wheel math) and `ChipScrollTests.cs`. Checked live with a stand-in for the VS Code plugin (VS Code is not
  running on this PC): opens at the start with `›`, Ctrl+Shift+Tab to the last chip scrolls to the end with `‹`, `{`
  shows the VS Code chip, reopening returns to the start. Not checked: the mouse wheel and hint clicks with a real mouse.
- **Plugin protocol and host** (user request; design agreed with the user, spec reviewed before the code). New
  [`plugins.md`](plugins.md): JSON-RPC 2.0, one message per line, the same over the pipe `\\.\pipe\GlazeLauncher.Plugins`
  (live plugins announce themselves) and over stdio (plugins described by a manifest in `%LOCALAPPDATA%\GlazeLauncher\plugins\`,
  started on demand); the handshake declares searches (push or query), result types extending `path` / `url` / `window` /
  `text`, and actions per type; instances of one plugin merge; window references give rows a workspace chip and let an
  action focus the plugin's window. New files: `PluginProtocol.cs` (parsing and checks), `PluginConnection.cs` (the line
  framing, requests, timeouts, closing a misbehaving connection), `PluginHost.cs` (pipe, instances, manifests, stdio
  processes in a job object, statuses), `PluginSearchProvider.cs` (a provider per plugin search, actions, window lookup),
  `SettingsWindow.Plugins.cs`. Changed: `Search.cs` (plugin scopes and kinds above 1000 through `PluginKinds`,
  `IScopedProvider`, `ScopeInfo`; the engine takes the plugin providers, lists their chips, prefixes and sections, and
  catches a plugin provider's errors), `MainWindow.*` (chips rebuilt when plugins change, a scope that goes away falls back
  to All, prefixes and placeholders from the engine, `ActionFlags.WaitForReply`: wait for the plugin, then close and
  `ResultAction.Then`, or show the failure on the row for 4 s), `ResultActions.cs` (`WaitForReply`, `Then`,
  `ActionFailedException`), `Actions.cs` (`RunWaiting`: usage only on success), `Settings.cs` (`plugins`), `App.*`
  (composition, alias names for plugin items, `plugins` pipe command, `settings:plugins`, quitting tells plugins). Sample
  plugin `docs/plugins/projects/` (PowerShell, stdio). Tests: `PluginTests.cs` (30, with a fake plugin on a real pipe and
  the sample run through PowerShell 7). Deployed and checked live (see Known issues); the installed launcher was backed up
  first. Left for later: the VS Code extension (separate repository), protocol additions (backlog).
### 2026-12-02
- **Clipboard history** (user request; feature 2 of 5, after Windows actions). New `ClipboardHistory.cs` and
  `ClipboardSearchProvider.cs`: the launcher listens for clipboard changes on its own window and keeps the text; the
  Clipboard scope (`"`, last chip) searches it, Enter pastes into the window that was in front, Shift+Enter copies, Ctrl+Delete
  forgets an entry, "Clear clipboard history" (↵ twice) in Ctrl+K and under `>`. User decisions: its own listener, not Windows'
  Win+V history (on this PC that history was on and not blocked by policy, but read from a background process it came back empty);
  prefix `"`; only in its own scope (`search.sectionSizes.clipboard` 0, changeable); 100 entries, 7 days; memory by
  default with `clipboard.persist` for a DPAPI-encrypted file; the switch `search.providers.clipboard` on by default;
  private entries always skipped; text only for now. New settings `clipboard.maxEntries`, `maxAgeDays`, `persist`
  (`Settings.cs`, clamped); `ResultKind.Clipboard`, `SearchScope.Clipboard` (`Search.cs`); the Search page's row and a
  "Clipboard history" section (`SettingsWindow.*`); `App.Composition.cs` (history, listener, paster, both providers,
  the switch starting and stopping the listener), `App.xaml.cs` (saves at quit, the clear command's alias name),
  `MainWindow` (`PreviousForeground`; an empty Clipboard scope says "Nothing copied yet"), `KeyCatalog.cs` (Ctrl+Del).
  Tests: `ClipboardHistoryTests.cs`, and the scope, prefix, footer and section-size tables updated on purpose. Deployed
  and checked live with synthetic text (see Known issues); pasting into real apps is left for the user.
- **Windows actions** (user request; feature 1 of 5: Settings pages, calculator, web search and clipboard history come
  later, each its own provider with its own switch). New `WindowsActionSearchProvider.cs` and `WindowsSession.cs`: Lock,
  Sleep, Hibernate, Shut down, Restart, Sign out, Turn off screen, Empty Recycle Bin in `>` and All's Commands section,
  subtitle `Windows`, with other words for each. User decisions: the switch `search.providers.windowsActions` is on by
  default; no per-action hiding; a second Enter for shut down, restart, sign out, sleep, hibernate and emptying the bin;
  shut down like the Start menu (hybrid when Fast Startup is on). New `ResultConfirmation` (`ResultActions.cs`): the
  result list's second Enter, with the row red and reading "Press Enter again to shut down" (`ResultItem.ArmedTitle`,
  `MainWindow.xaml` triggers; the action list's armed row is red now too). `MainWindow`: Enter arms or runs, other keys,
  a new query or scope and hiding cancel, `Refresh` keeps it through late results. `Settings.cs` (switch and table
  row), `SettingsWindow.Search.cs` (the row; "with Commands"), `App.Composition.cs`, `App.xaml.cs` (alias names). Tests:
  `WindowsActionTests.cs`. Not run live (see Known issues).
- **GlazeIndex review fixes, launcher side** (2 commits). `IndexStarter` no longer checks for an installed GlazeIndex
  service (the service mode was removed; see indexer.md); the File index page and folder browsing no longer mention
  `--install` or a service. A supervised start that finds another launcher running forwards nothing and exits with 3
  (`App.AlreadyRunning`); GlazeSupervisor then replaces that launcher instead of ending (supervisor/main.rs). Tests in
  `IndexStarterTests` and `GlazeSignalTests`.
- **Review fixes: no freezes, robustness, smaller files** (user request, from a code review of all launcher code; 10
  commits). Deployed and checked live through the pipe (home screen with recent files, file search, `!`, `^` with
  favorites and site icons, a pipe client that sends nothing dropped after 2 s and the next command served).
  - No disk or network waits on the UI thread: the home screen's recent files come from `PathExistence.cs` (checked in
    the background; a path on a server that's gone used to freeze the launcher until the supervisor killed it, on every
    open). Windows' recent items on the network aren't checked in the background read either. Icons: at most 1500
    kept, misses retried after a minute, network paths show the row's glyph instead of a shell lookup. The shell worker
    runs Enter's Explorer work ahead of queued icons; Open with a Windows handler runs on its own STA thread.
  - Providers refresh independently when the launcher opens (one slow or failing provider, e.g. a busy browser whose UI
    Automation times out, used to hold back or drop every refreshed result); UIA timeouts are caught.
  - GlazeIndex requests time out (3 s; 10 s for settings requests) instead of stalling file search and browsing until a
    restart; an unexpected reply reads as none.
  - `settings.json`: a save that fails (a scanner holding the file) is retried, then reported as not saved and changes
    nothing; `Changed` always carries the current settings, in order. A hand edit can swap the two hotkeys.
  - Workspace sync: a reload GlazeWM doesn't answer keeps the new `config.yaml` (only a refusal reverts) and is retried;
    the config written is the one GlazeWM reads (`GLAZEWM_CONFIG_PATH`); Ctrl+Alt+R syncs even when Windows and GlazeWM
    disagree on the monitor count; `config.yaml` replacements retried, `workspace-merges.json` written through a temp file.
  - GlazeWM's tree is read tolerantly (an odd node is skipped and logged once instead of failing every refresh); a reply
    GlazeWM never sent no longer shifts later replies. The cheat sheet keeps its keys when `config.yaml` is briefly
    unreadable.
  - Favorites query History again only after a new copy or other favorites; site icon copies moved to `cache\icons\`;
    copies cleared once when a setting turns off.
  - Housekeeping: faded frecency scores dropped from `usage.json`, the log rolls over past 512 KB, the pipe is current
    user only with a 2 s read timeout and backed-off errors, shell COM objects released.
  - Files split, behaviour unchanged: `MainWindow.*.cs` and `SettingsWindow.*.cs` partials, `App.Composition.cs`,
    one table each for provider switches and section sizes (`SaveToggle` for the settings window's check boxes).
  - Tests: `BackgroundWorkTests`, `IndexClientTests`, `GlazeClientTests`, `WorkspaceSyncTests`, `HousekeepingTests`,
    plus cases in the settings, hotkey, search options, cheat sheet, favorites and browser tab tests (520 in all).
  - Not done (backlog): the `--ensure` fast path, gating the pipe's debug commands, a per-session pipe name, one shared
    History copy, removing the static `Shared` instances, a key table for `HandleKey` / `InLauncher`.
- **The launcher fits the screen it opens on** (user request, after going from three screens to one laptop screen at
  150 %, where the fixed 720×~606 DIP window took 56 % × 76 % of the screen and would run off a 1080p screen at 150 %).
  Diagnosed live: the snapshot, monitor and DPI were right; the window just never compared its size with the screen.
  New `LauncherFit.cs` (`PixelRect`, `LauncherPlacement`): `windowWidth` is the maximum, a small screen gets at most
  half its work area's width (not under 560 DIP while there's room) and 65 % of its height, inside the work area
  (`Native.WorkArea`, `MonitorFromRect`). `MainWindow.PlaceOn` sets `Width` and `MaxHeight` from it; the list row in
  `MainWindow.xaml` is now `*`, so a capped window scrolls the list and keeps the footer. An open launcher fits itself
  again 1.2 s after GlazeWM's last `monitor_*` event. Large screens at 100 % are unchanged. Tests: `LauncherFitTests.cs`.
  Deployed to the installed copy and checked live on 1920×1200 at 150 % (960×780 px at 480,240). Not yet checked: a
  monitor change while open, mixed scaling, a visible taskbar.
### 2026-11-30
- **The launcher starts GlazeIndex when it isn't running** (user request, after file search silently stopped: the
  per-user index had been started from an agent's shell and ended with it). New `IndexStarter.cs`; `IndexClient` calls
  it when the pipe can't be reached, and `App` checks once at start. Settings `fileIndex.autoStart` (on) and
  `fileIndex.exePath` (empty); a check box at the top of the File index page. Never runs when the GlazeIndex service is
  installed, so a PC with the service behaves as before. Tests: `IndexStarterTests.cs` (candidates and order, the
  once-a-minute limit, service installed, off, start failure, settings). Checked live: with the index stopped, a
  launcher restart started it and it loaded its snapshot in 0.1 s.
- **Keyboard-shortcut cheat sheet on `!` (the Keys scope), the Keys hotkey and Ctrl+J / N / P** (moved from the older
  launcher's `ShortcutCatalog`, `ShortcutProvider` and key handling; the last of the migration sessions). The user's
  choices: the prefix `!` with the chip "Keys" (not "Shortcuts", the shortcut-folder section), `cheatSheetHotkey` empty
  by default, YamlDotNet as in the older launcher, a `--keys` option, Ctrl+K keeps opening the actions. New
  `KeyCatalog.cs` (`KeyEntry`, `KeyCatalog`, `KeyCatalogCache`) and `KeySearchProvider.cs`. `Search.cs`:
  `ResultKind.Key`, `SearchScope.Keys` (`!`, last chip), the "Keys" section, `ResultItem.Keys` (keycaps).
  `SteelControls.cs`: `KeyHints.KeysOnly` (every word a key combination) and `!` as a leading key. `MainWindow`: the row
  template draws `Keys` at the right; `ShowLauncher(scope)`, `ToggleKeys`; a default action that does nothing gets no
  `↵` in the footer; `NavigationKeys` (Ctrl+J / N / P) before the other keys. `Hotkey.cs`: `HotkeySpec`, so
  `HotkeyService` serves both keys (the launcher hotkey's behaviour, log lines and texts unchanged), `TryChange(null)`,
  `Conflict`. `App.xaml.cs`: the provider (Enter sends commands through `GlazeClient.RunCommand`), the Keys hotkey
  (id `0x4C32`), `--keys`. `Settings.cs`: `cheatSheetHotkey` (`""`), `search.providers.keys` (on),
  `search.sectionSizes.keys` (0, keyword-only), `navigation.emacsKeys` (on). Settings window: a Keys hotkey field (the
  shared key capture, Clear), the emacs-keys checkbox, a "Keyboard shortcuts" provider row. New package YamlDotNet
  18.1.0 (publish adds `YamlDotNet.dll`). Pinned tests changed on purpose: `!` is now a prefix, the scope lists and the
  home footer include Keys. Tests: `KeyCatalogTests.cs` (40), more in `ActionTests.cs`, `HotkeyTests.cs`,
  `GlazeSignalTests.cs`; 465 in all. Not deployed; see Known issues.
- **Shortcut folders** (moved from the older launcher's `ShortcutFolders` in `Places.cs`, `PlacesProvider` and
  `ShellLink`; its `ShortcutCatalog` is the keybinding cheat sheet, not part of this). The existing `indexedFolders`
  setting is now used (default still `[]`: no change until a folder is added). The user's choices: default empty, an
  own "Shortcuts" section right after Apps with 4 rows, in the Files scope `?` only, and GlazeIndex hits inside the
  folders hidden. New `ShellLink.cs`, `ShortcutFolders.cs` (`Shortcut`, `IPathProbe`, `ShortcutFolders`,
  `ShortcutFolderIndex`) and `ShortcutSearchProvider.cs` (provider, `ShortcutActions`). Network targets (UNC or mapped
  network drives) are never probed, resolved or given a shell icon; a network shortcut folder is refused. Folders open
  through `ActionKits.OpenFolder` (`folders.openIn`, Shift+↵); other items open with ShellExecute on a pool thread.
  `Search.cs`: `ResultKind.Shortcut`, the section, `?`. `Settings.cs`: `search.providers.shortcuts` (on),
  `search.sectionSizes.shortcuts` (4), `IndexedFolder.Clean`. `ResultActions.cs`: `ActionKits.FileExtras` split out of
  `File` (same actions in the same order); `ShowInFolder`, `CopyPath`, `ShellMenu` internal. `FileSearchProvider.cs`
  drops hits inside the folders while the provider is on. `App.xaml.cs` wires the index and describes `shortcut:`
  alias targets; the Aliases page tags them "shortcut". Settings › Search: a "Shortcut folders" provider row and a
  SHORTCUT FOLDERS section (list with badge tags, Add folder…, Remove, badge field). Tests: `ShortcutFolderTests.cs`
  (41), the scope table in `QueryAndScopeTests.cs`; 407 in all. Not deployed; see Known issues.
- **Browser favorites** (moved from the older launcher's `ChromiumFavorites`, `FavoritesProvider`, `FavoriteLocator`,
  `ChromiumHistory` and `UrlMatch.IsSameOrUnder`; the user's choices: an own "Favorites" section after Browser tabs with
  3 rows, site icons follow `browserTabs.siteIcons`, a `detectOpen` switch, Ctrl+↵ new tab and aliases, the folder list
  on Settings › Search). New `BrowserTabReader.cs` (the tab reading moved out of `BrowserTabSearchProvider.cs`, shared,
  one read per open; tab rows unchanged), `BrowserFavorites.cs` (`Favorite`, `BrowserFavorites`, `FavoriteHistory`) and
  `FavoriteSearchProvider.cs` (provider, `FavoriteStatus`, `FavoriteLocator`). `UrlMatch.IsSameOrUnder`;
  `BrowserData.Profiles` (shown profile names); `DatabaseCopies` makes a copy again at once when it was deleted (site
  icons' Clear removes all of `cache\`); `BrowserProfile.ResolveExecutable`. `Search.cs`: `ResultKind.Favorite`, in All
  and `^`, the "Favorites" section. `ISearchProvider.Offers` (default true) so favorites without folders don't keep the
  `^` chip. New settings `search.providers.favorites` (on), `search.sectionSizes.favorites` (3), `favorites.folders`
  (`["Launcher favorites"]`), `favorites.detectOpen` (on); Settings › Search: a provider row, a FAVORITES section (folder
  list, name box, Add, Remove) and "Detect open favorites". `App.xaml.cs` wires the provider, deletes the favorites'
  History copies when `detectOpen` goes off, and describes `fav:` alias targets; the Aliases page tags them "favorite".
  With no bookmark folder of those names the results and chips are as before (tested). The default-browser fallback
  (browser exe can't start) opens only http/https pages. Tests: `FavoriteTests.cs` (51), one in `BrowserTabTests.cs`, and the
  scope table in `QueryAndScopeTests.cs` updated. Not deployed; see Known issues.
- **Site icons for browser tabs** (moved from the older launcher's `ChromiumIcons`): new `BrowserData.cs`
  (`ProfileDirectories`, `DatabaseCopies`) and `SiteIcons.cs` (lookups on its own background thread). `Search.cs`:
  `ResultItem.PreferredIcon` / `ResultIcon`, a generic "icon the provider finds itself"; `MainWindow.LoadIcon` shows it
  at once when cached, otherwise swaps it in for the glyph. `BrowserTabSearchProvider.cs`: rows get a site icon request
  (the active tab's URL and the title); the tabs just read are looked up in advance; the address bar is read when
  `matchUrls` or `siteIcons` needs it; the browser table can be passed in (tests). New setting `browserTabs.siteIcons`
  (on; Settings › Search › Browser tabs, "Show site icons"). `App.xaml.cs` deletes `cache\` at start, on exit and before a
  crash replacement (only the resident instance, never a start that forwards its command), and when the setting goes
  off. New package `Microsoft.Data.Sqlite` 11.0.0 (as the older launcher; publish adds `e_sqlite3.dll` and four managed
  DLLs). Tests: `SiteIconTests.cs` (19). Not deployed; see Known issues.
- **Browser tabs v2** (moved from the older launcher; the user's choices: title cleanup always on, `matchUrls` off means
  rows exactly as before, only Edge and Chrome in the table): new `BrowserProfile.cs` (the browser table, `CleanTitle`) and
  `UrlMatch.cs`. `BrowserTabSearchProvider.cs`: browsers from the table instead of a hard-coded switch; titles cleaned;
  the bounded chrome walk also finds the address bar (`Edit` added to the walked types only when needed) and the tab
  items' `IsSelected` is cached, so the active tab gets the window's URL; the active tab matches by URL (score −60 like
  Explorer paths, so a title of the same quality wins; subsequence matches still dropped in All) and shows
  `(active) · <url>` in its subtitle. Selection, IDs, section, size and scopes unchanged. New setting
  `browserTabs.matchUrls` (on; `Settings.cs` `BrowserTabSettings`), a "Browser tabs" section on the Search page.
  `App.xaml.cs` passes the settings. Tests: `BrowserTabTests.cs` (29). Not deployed; see Known issues.
- **Folders open in an Explorer tab** (moved from the older launcher; the user's choices: default `window`, today's
  behaviour, and in `window` mode Enter never looks for open tabs; Shift+Enter always a new window): new setting
  `folders.openIn` (`window` | `tab`; Settings › General › Folders, "Open folders in an Explorer tab"). New
  `ExplorerFolders.cs` (`Decide`, `OpenAsync`, `Shared`). `ResultActions.cs`: `ActionKits.OpenFolder` builds every folder
  result's Enter (indexed folders, recents, browsing rows through `ActionKits.Folder`; known folders in
  `SearchProviders.cs`), with a Shift variant only in `tab` mode; `ShiftHint` labels it in the footer
  (`MainWindow.xaml.cs`; the workspace "stay" variants keep `+ ⇧ stay`). The other folder actions and their keys are
  unchanged; Shift+Enter on a folder had no binding of its own (it ran Enter). `Settings.cs`: `FolderSettings`.
  `App.xaml.cs` sets `ExplorerFolders.Shared`. Tests: `ExplorerFolderTests.cs` (15). Not deployed; see Known issues.
- **Explorer tabs as results** (moved from the older launcher; the user's choices: provider on by default, its own
  section): new `ExplorerTabs.cs` (the older launcher's `ExplorerTabs`, its Explorer tab source and `PathMatch`, now on the
  shared shell STA worker) and `ExplorerTabSearchProvider.cs`. New settings `search.providers.explorerTabs` (on) and
  `search.sectionSizes.explorerTabs` (3), with a row on the Search page. `Search.cs`: `ResultKind.ExplorerTab`, in the `^`
  and `<` scopes, section "Explorer tabs" after "Browser tabs"; the `^` and `<` placeholders mention Explorer tabs.
  `ResultActions.cs`: `ActionKits.ExplorerTab`. `Native.cs`: `FindWindowEx`. `App.xaml.cs` registers the provider.
  Browser tabs, their section and size are unchanged. Tests: `ExplorerTabTests.cs` (24 tests);
  `QueryAndScopeTests.cs` now expects the new kind in All, `<` and `^`. Not deployed; see Known issues.
- **Tab badge** (moved from the older launcher, restyled): a result can name the app it lives in
  (`ResultItem.SourceIconPath`, loaded into `SourceIcon` by `MainWindow.LoadIcon`); `MainWindow.xaml` draws it as a
  16 px chamfered chip (cut 3, `FaceBrush` fill, `ChipEdgeBrush` steel edge) over the icon's bottom-right corner.
  Browser tab rows now show the tab glyph as their icon and the browser as the badge (they showed the browser's icon
  before), so tabs stand out from windows; the Explorer tabs work can set the same property. `WindowIdentity.Remember`
  and `BrowserTabSearchProvider.Tabs` are test seams. The General page's binding-mode label is shorter so it doesn't
  wrap. Tests: a tab row's shape in `ProviderTests.cs`. Not deployed.
- **English keyboard while open** (moved from the older launcher, where the user relied on it): new setting
  `switchToEnglish` (default on; Settings › General, "Keyboard"). New `KeyboardLayout.cs` (`KeyboardLayoutSwitcher`,
  the older launcher's logic with the restore rule split out as `DecideRestore`); its Win32 imports are in `Native.cs`.
  `MainWindow.xaml.cs` applies it after the window has focus and restores it as it hides. Tests:
  `KeyboardLayoutTests.cs` (the older launcher's layout tests, the restore rule, the setting). Not deployed.
- **Opening through GlazeWM** (moved from the older launcher): new setting `glazeSignalMode` (default
  `glazelauncher-open`, empty = off; Settings › General, "Open through GlazeWM"). `GlazeClient.cs` subscribes to
  `binding_modes_changed` on its existing connection (no second socket) and raises `BindingModesChanged` without a tree
  re-query; `App.xaml.cs` toggles the launcher when the named mode turns on, like the hotkey. `--ensure` is a new command
  line option: a fresh start opens the launcher (as `--show`), a second start sends nothing (`App.ForwardedCommand`).
  The hotkey and every other command are unchanged, and nothing turns the mode on until the user adds the GlazeWM
  keybinding (Using it). Tests: `GlazeSignalTests.cs` (the older launcher's signal cases on `GlazeClient.Dispatch`, the
  setting, `--ensure`). Not deployed; see Known issues.
- **Settings window: General and Search pages** (from the backlog; the user's choices for this step: "Open windows first"
  as a switch, the home-screen sizes as the "max results", a scope with every provider off loses its chip and prefix,
  section size 0 = keyword-only). New settings, all defaulting to the behaviour before: `windowWidth`, `home.*`,
  `search.openWindowsFirst`, `search.providers.*`, `search.sectionSizes.*` (see Settings file); `hotkey` is now applied.
  New `Hotkey.cs` (`LauncherHotkey`, `HotkeyService`) replaces the fixed Alt+Space registration in `App.xaml.cs` (same log
  lines and 5 s retry at start). `Search.cs`: `SearchEngine` takes the `SettingsStore` and reads the switches, sizes, home
  limits and ranking option on each search; skips refreshing providers that are off; `AvailableScopes()`;
  `Scopes.HomeFooter` builds the empty-query legend (unchanged text by default). `ISearchProvider.SettingKey` (default
  null = always on), set by the app, window, tab, folder, file and command providers. `FileSearchProvider` asks the index
  for one more result than a files section above 11 rows. `MainWindow`: width, hidden chips, prefixes and Ctrl+Tab
  follow the settings when the launcher opens. `SettingsWindow.xaml(.cs)`: the two pages in the existing style. Tests:
  `HotkeyTests.cs`, `SearchOptionsTests.cs` (189 tests in all). Not deployed; see Known issues for what's unchecked.
- **Test project** `launcher.Tests/` (see Tests): characterization tests for matching, query parsing and scopes, ranking
  and sections, the home screen, providers, aliases, workspace groups, action lists and shortcuts, and settings, so the
  features moving over from the older launcher can't change today's behaviour unnoticed. Ideas from the older launcher's
  fuzzy, ranking and settings tests were adapted to this code. Production changes, none of them behavioural:
  `GlazeLauncher.csproj` `InternalsVisibleTo`; `Paths.DataDir` is created on first use and `Paths.UseDataDir` can move
  it; `Log` finds its file through `Paths` on each write; `UsageStore` takes an optional file path; `ShellIndex.Apps` and
  `Folders` have internal setters. One bug found: `KeyChord.ToString()` recursed forever (the record printed its own
  `WithoutShift`), which would have crashed any log line or message that formatted a chord; it now returns `Label`.
  `.gitignore` ignores the test build output.

### 2026-11-29
- **"Refined Steel" restyle of the launcher and its settings window** (the look the user chose from the style mockups,
  matching the Zebar bar). `App.xaml`: the bar's tokens replace the navy/lavender palette (lavender is gone everywhere,
  including the code-built scope chips and the match highlight). New `SteelControls.cs` (`ChamferBorder`, `KeyHints`,
  `TrackedText`). `MainWindow.xaml`: chamfered window outline with accent notches, chamfered search box, selected row,
  workspace and scope chips; keycap footer and action shortcuts; uppercase section headers with a rule and the prefix
  keycap. `Native.cs`: `SquareWindow` (DWM rounding and border off) and `SetChamferRegion`; `MainWindow` clips the
  window to a polygon region on `WM_SIZE`, so it stays an ordinary opaque window (no per-pixel transparency).
  `HighlightedTextBlock.cs`: matches are bold accent text, no background box. Selection motion (from the older
  launcher prototype): the 3 px accent bar springs up (BackEase, 180 ms) while the fill fades in (90 ms), only when
  ↑ ↓ moves the selection, not when typing re-selects; it respects Windows' animation setting. Enter hint on the selected
  row: `ResultAction.Glance` ("Open on ws 21", "Switch to ws 31", "Focus", "Move to ws 13", "Switch to tab · ws 31"),
  set by `ActionKits.App`/`Window` and the tab provider, falling back to the action's title; `ResultItem.EnterHint` is set
  only on the selected row from the actions the footer already builds, so unselected rows still build none.
  `ResultItem.BadgeHere` highlights the chip of a window on the current workspace. `SettingsWindow.xaml`: same tokens and
  chamfered text boxes, buttons, check boxes and rows; section headers like the launcher's; layout unchanged.
  `Native.DarkTitleBar` uses the new background and a steel edge. The footer's "+Shift: stay" now reads "+ ⇧ stay".
  Measured with a throwaway harness that compiles the launcher's sources against a fake GlazeWM snapshot (100 % DPI,
  software rendering, medians of 20 opens, alternating builds): opening (the Alt+Space path) about 32 → 35 ms until
  `ShowLauncher` returns, with the first frame 1–3 ms later than before; typing a query that changes the height about the same
  (≈ 20 ms). The window region itself costs nothing measurable (same numbers with it removed); the extra few ms are the
  richer row templates. Not deployed; checked offscreen only (see Known issues).
- **Slot 0 (Alt+0, Alt+Shift+0, `@0`).** Each group gets a tenth workspace, `10` / `20` / …: the hotkeys, `WorkspaceGroups.TryParse`,
  the pipe's `ws:focus:0` / `ws:move:0`, and the Move / Open on workspace › submenu (slot 0 last, Ctrl+0). Merges and
  restores treat it like the other slots. Checked through the pipe (21 → 20 and back).
- **`workspaceOrder` setting** (`Settings.cs`, `WorkspaceManager.cs` `WorkspaceGroups.LeftToRight`, `App.xaml.cs`):
  `leftToRight` numbers the monitors by position only, so a GlazeWM config that binds `11`–`19` to the leftmost monitor
  (while the primary is in the middle) works without the sync moving workspaces between monitors. The default
  `primaryFirst` keeps the old behaviour. Not in the settings window yet (edit `settings.json`). Checked on three
  monitors with the primary in the middle: the sync left `11`, `21`, `31` where the config puts them.

### 2026-11-28
- **Open with › and the settings window** (user request; the flow and the page list agreed with the user first). New
  `OpenWith.cs` (rules, Windows' handlers, Choose an app…), `SettingsWindow.xaml(.cs)` (Open with, Aliases and File index
  pages), `IndexClient.Settings.cs` (`IndexClient` made `partial`). `Settings.cs`: `OpenWithRule`, `openWith`.
  `ResultActions.cs`: `ActionKits.File` starts with the Enter rule and adds Open with ›; `ActionFlags.NoShortcuts`, which
  `ResultAction.FindExact` and the footer respect. `MainWindow.xaml.cs`: Ctrl+, (`SettingsRequested`) and
  `RefreshActionInput`. `App.xaml.cs`: `OpenSettings`, `--settings`, pipe `settings`, `settings:<page>`,
  `snapshot:settings`. `SearchProviders.cs`: the "Launcher settings" command. `Native.cs`: `DarkTitleBar`. Installed through
  the supervisor (this build also carried the recently opened files and Exclude from the index changes, logged separately). Checked with pipe snapshots: `AGENTS.md` › Ctrl+K shows Open
  with ›, which lists Visual Studio Code, Antigravity and Notepad (Windows) and Choose an app…; `notepad` there lists
  indexed exes (the `WindowsApps` Notepad entry was removed after this check); a typed full path to `where.exe` › Always offer, and use for
  Enter on .md saved `{"name": "where", …, "enter": true}`, opened the file, and then Ctrl+K began with "Open with where ·
  your Enter app" and "Open with default app", the footer read "↵ Open with where", and Open with › listed it first as
  "your app · ↵ default"; the settings window's three pages rendered (the File index page with C, D, E on, F and H off, G
  greyed as exFAT); Remove (pressed through UI Automation) deleted the test rule and kept the alias; Ctrl+, opened the
  window. Left: General (hotkey), Search and Workspaces pages.
- **Recently opened files, Exclude from the index, quieter tab matches** (small backlog items). New `WindowsRecent.cs`;
  `FileSearchProvider.Recents` adds its items; `ProviderResult` gained `HomeSection` / `HomeRank`, and `SearchEngine` shows
  such results under their own header on the home screen. `ResultActions.cs`: `ActionKits.Folder` ends with Exclude from
  the index (confirm) or Include in the index again (`excluded`, passed from browse rows); `IndexClient.Shared` and
  `ExcludeAsync`. `BrowserTabSearchProvider.cs`: in the All scope, tabs need a substring match or better. Installed
  through the supervisor. Checked with pipe snapshots: the home screen shows "Recently opened" (ComfyUI output folders and
  images, opened 16:13); `chrome` no longer lists YouTube tabs by scattered letters; Ctrl+K › `exclude` on `mods` asked for
  a second Enter, then GlazeIndex's settings listed the folder and browsing showed it as excluded; Include in the index
  again emptied the list. GlazeIndex's `recent` request was tried first and dropped (app data, not opened files). The
  settings-window session was told which files this touched.
- **`^` selects the Tabs scope** (user request; Tabs had no prefix). `Search.cs` (`Scopes.List`) and the All footer.
  Checked with a pipe snapshot: `^youtube` opens Tabs with the three YouTube tabs.
- **Sections, scope chips and prefixes** (user request; prefixes agreed with the user after checking PowerToys Run's
  docs). `Search.cs`: `ResultKind`, `SearchScope`, `Scopes` (chips, prefixes, placeholders), `SearchEngine.Search` takes a
  scope and builds the top hit, sections and "Show all" rows, header rows (`ResultItem.IsHeader`, `ScopeLink`).
  `SearchProviders.cs` / `BrowserTabSearchProvider.cs` / `FileSearchProvider.cs`: every provider has a `Kind`;
  `SearchContext.Scope` and `ListAll` (an empty query in a scope lists everything); files ask for 60 in the Files scope.
  `MainWindow.xaml`: header layout in the result template, a chip strip row. `MainWindow.xaml.cs`: prefixes in
  `QueryBox_TextChanged`, Ctrl+Tab, Backspace back to All, ↑ ↓ skip headers, Enter / → on "Show all", scope-aware
  footer and placeholder. Installed through the supervisor. Checked with pipe snapshots: the home screen's Recent / Open
  windows headers; `chrome` → Top hit (the YouTube window), Apps, Browser tabs, Files and folders with their hints;
  `>` lists all nine commands; `<` lists windows and tabs; `?dragon` searches files; ↑ from the top lands on "Show more
  files and folders" and Enter opens the Files scope; Ctrl+Tab moves to Commands; `>chrome` says "No commands match".
  Not checked with the real keyboard and mouse (chip clicks).
- **Reverse the browse sort with Ctrl+Shift+S** (user request). `FolderBrowser.cs`: `Reversed` (reset by Ctrl+S), the
  listing cache key includes it, reversed listings take the end of the service's order (`IndexClient.ChildrenAsync` gained
  `offset`), name Z–A keeps folders first; the chip reads `name A–Z` / `name Z–A` / `largest first` / `smallest first` /
  `newest first` / `oldest first`. Checked with pipe snapshots at `D:\`: smallest first starts with GoG (0 B), name Z–A with
  wine_prefixes and the folders above the file. The user confirmed folder browsing works with the real keyboard.
- **Folder browsing** (user request; design in `backlog.md`, "Navigation, scopes and settings"). New `FolderBrowser.cs`;
  `IndexClient.cs` gained `ChildrenAsync` and `SearchInAsync` (JSON requests) and reads `files`, `hidden`, `excluded`;
  `ResultItem.BrowsePath` marks folders (`FileSearchProvider.Item`, known folders in `SearchProviders.cs`); `MainWindow`:
  → opens a folder, ← / Backspace go up, Ctrl+S sorts, Esc restores the search; the result footer shows `→ browse` on
  folders; `App.xaml.cs` shares one `IndexClient`. Installed through the supervisor. Checked with pipe snapshots:
  `dragon age mods` › → on `mods` lists `dazip` and `override` with sizes, counts and dates; Ctrl+S sorts by size;
  `tooltip` finds `Detailed ToolTips.override` `in override`, highlighted; ← selects `mods` in its parent; Ctrl+K and Esc
  come back to the listing; Esc again restores the search; `D:\` by size starts with SteamLibrary (904.6 GB); ← at the root
  stays there; `windows` at `D:\` lists deep matches with their paths. Not checked with the real keyboard.
- **Shell submenu, numbered action rows, bold matches** (user requests, the small items of the "Navigation, scopes and
  settings" proposal in `backlog.md`). `ResultActions.cs`: `ShellMenu` replaces the six shell rows with one "Open shell
  here ›" / "Open shell in its folder ›" row (Ctrl+↵ / Ctrl+Shift+↵ on folders still work, found in the submenu).
  `MainWindow.xaml.cs`: the action filter also searches one submenu level (substring or better), Ctrl+1…9/0 run the rows
  as numbered (`RunNumberedRow`), Ctrl+digit labels are hidden in the list, and the result footer lists a hint-less
  submenu's shortcuts. `MainWindow.xaml`: a number column. `HighlightedTextBlock.cs`: matched letters Bold (were SemiBold).
  Installed through the supervisor. Checked with pipe snapshots: a folder shows 4 numbered rows; `admin` lists the three
  elevated shells with the path prefix; Ctrl+2 opens the shell submenu; a file's row carries its folder; `13` on a window
  finds "Move to workspace 13"; the footer reads `Ctrl+↵ Terminal   Ctrl+Shift+↵ Terminal as administrator`. The user
  confirmed the keys work with the real keyboard on a folder.
- **Terminal, PowerShell and Command Prompt in a file's folder, each also as administrator** (user request: two
  `GlazeIndex.exe` results, one in Program Files and one in the build folder, each needs a terminal in its own folder).
  `ResultActions.cs`: new `ShellActions` builds the shell rows for both folders and files; every elevated variant is now a
  row of its own (before, PowerShell and cmd had it only as Shift+↵), and folder rows read "Open Terminal here". Installed
  through the supervisor. Checked through the pipe with snapshots: `glazeindex.exe` lists both copies; Ctrl+K on the build
  copy shows the six shell rows with its folder, `admin` filters to the four elevated rows; folder shortcuts unchanged.
  Not checked: opening the shells (elevated or not) with the real keyboard.
- **↑ ↓ and Tab wrap around** in the results and the action list (user request). `MainWindow.xaml.cs`: `Move` takes
  `wrap`; Page Up / Page Down still stop at the ends. Installed through the supervisor (this build also carries the file
  search changes below; GlazeIndex wasn't running, so it logged `file search is off for now`). Checked through the pipe
  with snapshots: ↑ on the first `command prompt` result selects the last, ↓ returns to the first, ↑ in Ctrl+K selects
  "Add alias…".
- **Added file and folder results from GlazeIndex** (the new file index service, `docs/indexer.md`). New `IndexClient.cs`
  and `FileSearchProvider.cs`; `ActionKits.Folder` / `File` (`ResultActions.cs`); `Actions.OpenPath`, `OpenShell`
  (Terminal / PowerShell / cmd here, also elevated), `RunFileAsAdmin`, `CopyText`; `TryRunAs` takes arguments and a
  working directory; `ResultItem.FixedTitleMatches`; `MainWindow.RefreshResults`. Checked through the pipe with the service
  running: `tooltips` and `dragon tooltips` (snapshots). Not yet checked: the terminal actions and Copy path with the
  real keyboard, and file recents on the home screen.
- **Added Run as administrator to app results** (Ctrl+Shift+↵). `ShellIndex.cs`: `AppEntry.IsPackaged` and
  `CanRunAsAdmin` (`CanElevate`: program extension for Win32, `HostEnvironment` = 2 for packaged). `ResultActions.cs`:
  `KeyChord.CtrlShiftEnter`, the action in `ActionKits.App` (a disabled row for UWP apps). `Actions.cs`: `RunAsAdmin`
  (`runas` on the AppsFolder item, exe fallback, off the UI thread, error 1223 logged as a cancel). `MainWindow.xaml.cs`:
  the footer skips inert actions and inert rows show no shortcut. Published and installed through the supervisor. Checked
  through the pipe, then confirmed by the user with real UAC prompts (approve and cancel) on PowerShell 7, Terminal and
  WhatsApp; a cancel on an AppsFolder item logs nothing (see Known issues).
- **The user confirmed aliases and Ctrl+K with the real keyboard.** Known issues updated.
- **Windows a dead GlazeWM left hidden come back.** Reported: ChatGPT was open and on the taskbar, but the launcher only
  offered to launch it. Cause: the user turned GlazeWM off at 22:51 on 2026-11-27 while ChatGPT, Notepad, Signal, Steam and Task Manager were on hidden workspaces. GlazeWM's watcher doesn't
  uncloak, and the GlazeWM started at 09:55 skipped the cloaked windows. Uncloaked those five by hand, and GlazeWM adopted
  them. New `WindowRescue.cs` does this automatically (see How it works); `App.xaml.cs` creates it and adds the
  `debug:rescue:` pipe command. The Settings app's frame window is also shell-cloaked and outside GlazeWM; it was left alone.
  Tested end to end by killing GlazeWM: two hidden windows uncloaked after 3 s, adopted by the next GlazeWM (started
  through the launcher's own search, since an agent's shell would start it inside the Claude app's package). GlazeWM's
  watcher crashed during its cleanup in that test (access violation in `combase.dll`).

### 2026-11-27
- **Added aliases.** Design agreed with the user first: exact and prefix matching only; apps, folders and commands; a tag
  when the alias matched, and per-result removal. New `Aliases.cs` (`AliasBook`). `Search.cs`: `ResultItem.MatchedAlias`
  and `AliasText`, `SearchEngine` takes the `AliasBook`. `SearchProviders.cs`: `SearchContext.AliasHits` and `WithAlias`,
  used by the app, folder and command providers. `ResultActions.cs`: `ResultAction.Input`, `InputPlaceholder` and
  `ThenQuery`, flags `KeepOpen` and `Disabled`, `IsInert`, and `ActionKits.Aliases` / `WithAliases`. `MainWindow.xaml(.cs)`:
  `ActionLevel` can rebuild itself and be a text-entry level, keep-open actions, the alias tag, muted inert rows.
  `Settings.cs`: `SettingsStore.IsBroken`. `App.xaml.cs` builds the `AliasBook` and describes alias targets for "Move".
  Published and installed through the supervisor; the user's `codex` → ChatGPT alias was added during testing and kept.
  - Checked through the pipe with snapshots: Add alias on ChatGPT (the app's ID is `OpenAI.Codex_…!App`), `codex` finds it with
    the tag, `cod` ranks it first, `dex` doesn't find it; the duplicate and `a@b` rows are inert; a second alias `gpt`, then
    Aliases › showed both and removing `gpt` kept the list open with `codex`; on Downloads, `codex` offered "Move … from
    ChatGPT"; `dl` on Downloads worked and removing it closed the submenu; `codex @3` defaulted to Open on workspace 13;
    the alias survived a restart (`settings: loaded (1 aliases …)`).
- **Added result actions and the settings file.** New `ResultActions.cs` (`ResultAction`, `KeyChord`, `ActionContext`,
  `ActionKits` with app, window and workspace-slot actions) and `Settings.cs` (`LauncherSettings`, `SettingsStore`).
  `ResultItem` (`Search.cs`) lost `Activate`, `FooterText` and `SupportsWorkspaceTarget` and gained `Actions`; every
  provider (`SearchProviders.cs`, `BrowserTabSearchProvider.cs`) now supplies actions, and footers are built from them.
  `Actions.cs` replaced `ActivateOptions` with explicit methods and added Close, End task and Open file location
  (`Native.cs`: `PostMessage`, `WM_CLOSE`). `MainWindow.xaml(.cs)` shows the action list in place of the results with a
  chip in the search box, submenus, filtering, the End task confirmation and the shortcut lookup; `App.xaml` adds
  `DangerBrush`. `App.xaml.cs` loads and watches the settings and adds the `actions`, `back` and `key:` pipe commands.
  Design agreed with the user first (Ctrl+K and → open the list; same window; providers own their actions).
  Published and installed through the supervisor.
  - Checked through the pipe on throwaway windows: filter + submenu; Ctrl+Shift+7 moved a window to 27 and stayed on 22;
    Ctrl+3 moved one to 23 and followed; Ctrl+Enter brought one from 27 to 22; Ctrl+W closed one normally (its close
    handler ran); End task armed on the first Enter (process alive) and killed it on the second (no close handler).
    Open file location on Chrome opened Explorer in its Application folder, and Ctrl+W closed that Explorer window.
    → opened the actions and then the submenu, ← ← went back to the results with the query and selection restored, Ctrl+K
    then Esc Esc closed the launcher. `notepad @7` made "Move to workspace 27" the default with a Shift "stay here" variant.
    `netflix` finds nothing (Store ads stay filtered).
  - Settings checked with a harness on a temp file (defaults written, hand edit with comments loaded, broken JSON kept the
    last good settings and blocked saving, unknown keys kept, own writes not reloaded). The installed launcher wrote the
    default file on its first start.
  - Fixed during testing: the pipe's `enter` acted on the stale selection while the launcher was hidden.
  - Not yet checked: see Known issues.
- **Added GlazeSupervisor**, a small Rust watcher in the new `supervisor/` folder, installed next to the launcher. GlazeWM now
  starts it, and it starts the launcher with `--supervised`, restarts it after a crash or a kill (with backoff), ends and
  restarts it when Windows reports it hung, and exits when the launcher quits normally. In supervised mode, `App.xaml.cs`
  starts no replacement of its own and doesn't register Windows' restart. New `debug:hang` pipe command.
  - Chose the watcher over a supervisor that owns the hotkeys (the user agreed): no extra hop on key presses and no
    foreground-rights hand-off.
  - Checked with the supervisor started by GlazeWM: `debug:crash` restarted at once (`0xE0434352`); `Stop-Process` restarted
    after the 2 s backoff; `debug:hang` was reported not responding three times 2 s apart and ended about 11 s into the hang,
    then restarted after the 10 s backoff; Quit made the supervisor exit; starting the supervisor while an unsupervised
    launcher ran replaced it with a supervised one. The supervised launcher registered all hotkeys and synced.
- **Added the workspace manager and took over the workspace keys.** New `WorkspaceManager.cs` (groups for up to six
  monitors, target monitor from the foreground window or cursor, Alt+N, Alt+Shift+N, automatic sync with merge and restore).
  `App.xaml.cs` registers Alt+1…9, Alt+Shift+1…9 and Ctrl+Alt+R while GlazeWM is connected, and adds `--sync` and the
  `ws:focus:N` / `ws:move:N` pipe commands. `GlazeClient.cs` raises `EventReceived` and `ConnectionChanged`, subscribes to
  `user_config_changed`, and `WmSnapshot.ResolveWorkspace` uses the group rule and `TargetMonitor`. `MainWindow.xaml.cs` opens
  on the monitor you're on. `Native.cs` adds monitor and class-name helpers. The Sync command now runs in the launcher.
  GlazeWM config changes are in [`glazewm.md`](glazewm.md). Published and installed.
  - "PC screen only" test by the user: 21 merged into 11 (windows moved) and 22 into 12 (renamed). Two problems found and
    fixed: Chrome on 19 had maximized itself during the display change, so GlazeWM treated it as fullscreen and Signal tiled
    behind it (now re-tiled by the sync); and the emptied 21 stayed on the bar (now removed by the sync). Neither fix has been
    through a real display change yet. `WmWindow` now carries GlazeWM's window state.
  - Extend after that: 11 → 21 and 12 → 22 were renamed back (restore works). Then "Second screen only": the first sync timed
    out while GlazeWM was busy; a later one merged 21 → 11 and 22 → 12 by rename. GlazeWM's layout was right, but the windows
    sat where Windows had moved them (about two thirds of the screen). Added the timeout retry and redraws at 2 s and 5 s.
  - Back to Extend: Jellyfin (22, left screen in GlazeWM) was physically on the right screen more than a minute later, so
    something moved it after the redraws. `wm-redraw` put it back. Replaced the fixed redraws with the 30 s settle watch.
    Checked with a throwaway window pushed out of its tile 1.5 s after a sync: the +2 s check logged it and put it back.
  - Final round by the user (19:18 one screen, 19:19 back to two): merged by rename both times and renamed back, and the user
    confirmed the windows landed right. No settle check had to step in on that run.
  - Checked: the sync at connect and after the config reload found the anchors and changed nothing (the layout was already
    right). Through the pipe, Alt+8 and Alt+4 went to 28 and 24 with Jellyfin (left screen) in front, which matches
    Windows' foreground window. Alt+Shift+7 on a throwaway window moved it from 22 to 27 and followed it.
  - Not yet checked: see Known issues.
- **Added crash recovery.** `App.xaml.cs` logs UI-thread errors and keeps running, replaces itself after five within 10 s,
  logs background-thread crashes and starts a replacement (`--detached --restart`) before the process ends, and registers
  with Windows' application restart. `Native.cs` adds `RegisterApplicationRestart`. Debug pipe commands `debug:throw` and
  `debug:crash` exist for testing. Published and installed.
  - Checked on the installed launcher: one UI error left it running; a background crash after 67 s was replaced within about
    a second; a burst of five UI errors after 66 s was replaced; a crash 5 s into a replacement was not restarted (loop guard).
  - Found that Windows Error Reporting is disabled on this PC, so Windows' own restart never fires here. The first version
    relied on it and left the launcher down after a crash; the self-replacement was added because of that.
  - Fixed during testing: the uptime check first measured from the error instead of from process start.
- **Restore minimized windows, and go to a workspace with a bare `@N`.** `Actions.cs` restores a minimized window after switching
  to its workspace and waits for GlazeWM to see the restore before `focus --container-id` (`Native.cs` adds `IsIconic` and
  `ShowWindow`; `GlazeClient.cs` adds `WindowStateAsync`). New `WorkspaceSearchProvider` in `SearchProviders.cs`, registered in
  `App.xaml.cs`, shows "Go to workspace N" when the query is only `@N`; `ProviderResult.Pinned` puts it above ranked results
  (`Search.cs`). Published and installed.
  - Checked with a throwaway test window: minimized on ws 23 and picked from ws 22, then from ws 23 itself. Both times it came
    back tiled, in the foreground, and focused in GlazeWM. Without the wait, Windows showed it but GlazeWM's focus stayed on
    the previous window. `@19` + Enter switched to ws 19; a snapshot of `@3` on ws 19 showed "Go to workspace 13" on top.
  - Not checked: a minimized floating window, and an app that minimizes to the tray.
- **Added extension-free Chrome and Edge tab search.** `BrowserTabSearchProvider.cs` reads only tab titles and IDs from each GlazeWM-managed browser's Windows UI Automation tab strip. `SearchProviders.cs`, `Search.cs`, `App.xaml.cs`, and `MainWindow.xaml.cs` refresh provider data asynchronously on open. `Actions.cs` logs activation failures by usage key. Published and installed the build. Verified inactive tab selection and foreground focus on a hidden workspace in Chrome and in Edge with both horizontal and vertical tabs. Closed the isolated browser test windows and cleaned up their profiles.
- **Use Windows icons for launcher folders.** `Native.cs` and `IconCache.cs` request each folder's icon by Known Folder ID on the shared background worker, fall back to the resolved folder path, and deliver cached images to all waiting results. `App.xaml.cs`, `SearchProviders.cs`, `Search.cs`, and `MainWindow.xaml.cs` pass the folder ID, warm the icons, and show the generic outline while the Windows image is unavailable. Published and installed the build. Verified distinct Windows icons for Downloads, Documents, Pictures, Desktop, Music, and Videos, and the standard Windows folder icon for Home.
- **Added current-user folders to launcher search.** `KnownFolder.cs` resolves seven standard Windows folder IDs for the current account. `ShellIndex.cs` (formerly `AppIndex.cs`) caches them alongside the app catalog. `SearchProviders.cs`, `Search.cs`, `App.xaml.cs`, `Actions.cs`, and `MainWindow.xaml.cs` add the folder provider, shell activation, and result handling. Published and installed the build. Checked the Downloads, Documents, and Pictures results and verified that selecting Downloads opened its registered path in File Explorer.
- **Filtered Store placeholders out of GlazeLauncher.** `launcher/AppIndex.cs` checks the current user's main and optional packages once per background index rebuild. It excludes missing packages, packages marked as stubs on supported Windows versions, and direct Store product links. If Windows denies or fails the package query, the launcher logs it and keeps the shell catalog available. `GlazeLauncher.csproj` targets the Windows SDK projection for the package APIs. Deployed the launcher and both WinRT assemblies. Six stubs went away on this PC, reducing the index from 267 to 261. Checked that Power Automate's stub disappears and that Microsoft Store, Calculator, and Visual Studio Code remain searchable.
- **Added search providers and prioritized open windows.** `SearchProviders.cs` separates app, window and command results. `Search.cs` ranks a shared match tier and workspace ahead of provider priority and usage. `Actions.cs`, `App.xaml.cs` and `MainWindow.xaml.cs` use provider-owned actions and result metadata.
  - Checked ranking, recents, provider priorities, activation callbacks and highlight fields with a local harness. Published and installed the launcher. From ws 14, `cla` selected Claude's Window result above its Application row, and Enter made the existing Claude window visible and foreground on ws 11.
- **Added launcher transitions and match highlights.** `MainWindow.xaml` and `.xaml.cs` add a short opening effect and clearer selection and search focus, with motion controlled by Windows' animation setting. `Search.cs`, `HighlightedTextBlock.cs`, and `App.xaml` highlight the characters found by the existing matcher. The ranking comparison passed for 20,000 queries. Published and restarted the installed launcher.
  - Checked the opening and settled frames, the `sig` prefix, the `vsc` initials with a workspace target, and a process-only `windowsterminal` match in the subtitle.
- **Fixed switching to an open window on a hidden workspace.** GlazeWM 3.10.1's `focus --container-id` changed focus order without redrawing the old and new workspaces. `launcher/Actions.cs` now explicitly switches to a hidden workspace before focusing the selected window. The same path handles windows that the launcher moves and follows. Published and restarted the installed launcher through GlazeWM.
  - Checked Signal from ws 11 through the launcher pipe. Before the fix, GlazeWM focused ws 19 while Windows kept Signal cloaked. After deployment, Signal was visible and foreground on ws 19. Re-selecting it on ws 19 kept it visible and focused.
- **Added GlazeLauncher.** It finds apps, open windows and GlazeWM commands; focuses an app that's already open instead of starting another; launches or moves
  to a workspace with `@N` / Ctrl+1…9 (+Shift to stay); and ranks results by per-workspace frecency. GlazeWM config changes are in [`glazewm.md`](glazewm.md).
  - Checked: build and ReadyToRun publish; GlazeWM IPC connect and events; indexing (267 apps, ~400 ms); search ranking and icons via
    `snapshot`; `notepad @3` + Shift opened on ws 23 (focus was on the secondary monitor) while the view stayed on 21; a start via GlazeWM
    `shell-exec` relaunches detached; the real instance shows on the focused monitor, takes foreground and hides.
  - Fixed along the way: black result text (ListBox default foreground), Google Chrome ranking below its own windows, and memory (software rendering).
  - PowerToys Run held Alt+Space; the user turned it off, and **Alt+Space then opened the launcher** (confirmed by the user, no restart needed).
