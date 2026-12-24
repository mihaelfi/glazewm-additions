# GlazeLauncher: workspace-aware app launcher

Read this when you work on the launcher (`launcher/`) or its supervisor (`supervisor/`). Ideas and bugs are in
[`backlog.md`](backlog.md#launcher). New "do something with this result" features are result actions (see Result actions).

A resident WPF (.NET 10) app in `launcher\` in this repository, installed to `%USERPROFILE%\.glzr\launcher\`,
data in `%LOCALAPPDATA%\GlazeLauncher\`. It replaces PowerToys Run on Alt+Space
(PowerToys Run is turned off; Command Palette stays on Win+Alt+Space) and knows about GlazeWM's monitors,
workspaces and windows. Same performance rule as the bar: it stays resident with its window pre-created,
gets pushed updates from GlazeWM instead of polling, and does shell work on one background STA thread.

## Using it

The home PC runs the 2026-12-24 office release (Processes, recent searches, rank adjustments) with the monitor fix under the 2026-12-17
GlazeSupervisor. Its Alt+Space binding signals GlazeLauncher from GlazeWM and runs `GlazeSupervisor.exe --ensure`. The VS
Code extension is installed at version 0.2.0. Both Chrome profiles run the browser extension 0.3.1,
loaded unpacked from the plugins checkout.

- **Notification-area icon** opens Settings on click. The context menu opens the launcher, Settings, or Keyboard
  shortcuts, turns Present mode on or off, or quits GlazeLauncher.
- **Present mode** starts off every time. Search for `present` or `demo` in All or Commands to toggle it.
  `start presenting`, `show keys on screen` and `show keystrokes` request On. `stop presenting`, `hide keys` and
  `turn off presenting` request Off even when already off. The stable alias, pin and usage key is `cmd:Present mode`.
  **Ctrl+K** on this result opens configuration and the available speaker controls. F1 opens the corresponding
  setting for review. Try `show mouse clicks`, `bigger keys`, `choose presentation screen` or `pause presentation`.
  - **Before sharing**, use Settings › Present mode › Preview. Four seconds of sample cards show the effective
    line count, size and placement without starting input capture. Share the chosen display to include the overlay.
    A single shared window may exclude it. Compact uses one small line for two seconds. Teaching uses three large
    lines for six seconds and shows shortcut hints when you click launcher controls. Both presets turn off Keep.
  - **Pause** removes input hooks, clears cards and ripples, and leaves a PAUSED badge. Resume starts fresh.
    Use the tray, Settings, the optional pause shortcut or `pause presenting` and `resume presenting`.
    `clear keys` discards the cards without stopping. `replay last shortcut` repeats one safe card from memory.
    Stop clears all presentation state immediately. A refused keyboard hook turns the session off. A refused
    mouse hook leaves a KEYS ONLY badge. Pause and resume to retry.
  - **Privacy**. The overlay uses fixed captions. It omits raw commands, custom mode names, project names, file
    paths, URLs, clipboard values, window titles and plugin text. Normal typing has no caption. An accepted action
    can teach a prefix like `#` or show Space for View image. The separate **Private launcher view** limits the
    launcher to built-in commands, setting links and Help, including while paused. It skips history, personal
    results, plugin providers and previews. The typed query, Settings, the bar and other apps remain visible.
  - **Display**. Follow focus, choose Primary or pin a specific device. Recognized shortcuts can come from
    any monitor. Click rings stay on the chosen screen. Missing devices normally fall back to focus. With
    **Require presentation display**, losing the pinned device pauses capture. Reconnect or choose another
    display and resume manually. A different port can change a monitor's device ID.
  - **Cards**. GlazeWM and global launcher shortcuts use the configured keys. Optional Windows shortcuts
    apply outside the launcher. Inside it, holding Ctrl alone for 350 ms while result numbers are visible
    shows “Press a number to run that result” with a Ctrl keycap. The numbers appear immediately.
    Releasing Ctrl or pressing another key before the delay cancels the hint. Private view, Help and the
    actions menu have no numbered results and skip the hint. A repeat of an action increments ×N and
    replaces its old outcome. Window-manager outcomes use the next snapshot within half a second. Plugin
    replies are matched to their invocation. Card count is capped by available height. With reduced motion
    the stack moves without sliding and click rings stay still. Elevated windows may suppress key events.
  - **Zebar captions** are opt-in. With the matching bar and collector, switching workspace, choosing a
    window and starting a timer can show a caption. No titles, process IDs, labels or timer values are sent.
- **Alt+Space** toggles it (the `hotkey` setting; Settings › General changes it, or search for it with Ctrl+F there). It opens centred on the monitor GlazeWM has focused, a fifth of the way down. Esc, or clicking elsewhere, closes it.
  It fits that monitor's work area (`LauncherFit.cs`): `windowWidth` is the most it gets, and on a small screen it takes
  at most half the work area's width (not under 560 DIP while there's room) and 65 % of its height, the list scrolling
  instead. A 1080p screen at 100 % keeps 720 DIP and the full nine rows; a 1920×1200 laptop at 150 % gets 640×520 DIP.
  When the monitors change while it's open, it fits itself again once they settle (1.2 s).
  The content fades and slides into place over 125 ms. Typing, navigation, closing and opening a result respond immediately.
- **Tray icon:** while the launcher runs it has an icon in the notification area (a steel tile with a lens; the tooltip
  names the hotkey), so you can see it's running and reach it without knowing the hotkey. A left click (or Enter on the
  focused icon) opens **Settings**. A right click opens a menu: Open launcher, Settings… (the default), Keyboard
  shortcuts (the Keys cheat sheet), Present mode (checked while on, with the session status in the tooltip), speaker controls and Quit
  GlazeLauncher. Quit stops the supervisor too (exit code 0), so the workspace
  keys stop until GlazeWM starts it again. Windows 11 puts a new icon in the overflow (^) at first; drag it onto the
  taskbar to keep it in view. No icon means the launcher isn't running; see [Is it running?](#is-it-running).
- **Focus border:** the launcher draws the focused window's border itself, the same on Windows 10 and 11: a ring in
  GlazeWM's border colour, 3 px at 100 % scaling, with smooth rounded corners (8 px, like Windows 11's windows), in the gap
  around the window GlazeWM focuses. GlazeWM's own borders use a Windows 11 API (nothing shows on Windows 10), so its config
  turns them off (`window_effects`, see glazewm.md). The ring follows moves, resizes, closing and workspace switches at
  once, and stays away from maximized and fullscreen windows (they have no gap). On by default; Settings › Appearance, "Focus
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
        - 'shell-exec %USERPROFILE%/.glzr/launcher/GlazeSupervisor.exe --ensure'
      bindings: ['alt+space']
  ```

  - **Launcher running:** the signal toggles it within milliseconds. `GlazeSupervisor.exe --ensure`, started alongside,
    only checks the launcher's mutex (`Local\GlazeLauncher.Instance`) and exits: about 50 ms and under 30 ms of CPU, no
    log. Until 2026-12-15 the binding ran `GlazeLauncher.exe --ensure`, a whole .NET/WPF start on every press (about
    0.4 s and 0.35 s of CPU, plus the security software's look) that found the launcher running and exited; that still
    works, and the installer moves it (installer/README.md).
  - **One press, one toggle** (`SignalGate.cs`): GlazeWM runs the binding on every key-down its hook sees, keyboard
    auto-repeat included, and delivers them in bunches while it's busy, so one press can signal several times (3–40 ms
    apart, or once more after the keyboard's repeat delay when held). Signals are stamped when they arrive, before they
    wait for the UI thread. A signal that arrived while the open or close it caused was still running is ignored, and none
    changes anything within 250 ms of the launcher actually appearing or disappearing (not of the signal: a slow open,
    2.2 s once, must not use that time up). A signal within the repeat delay (Windows `KeyboardDelay`, 250–1000 ms) plus
    150 ms of the previous one, or of the launcher appearing or disappearing when that came later, is the same key still
    held, while the launcher is open or after a signal closed it, unless a key went up in the launcher in between
    (GlazeWM swallows the key-downs, not the key-ups). The log says `signalled: show`, `hide` or `ignored (same key
    press)`, with `(arrived N ms ago)` when it waited in the UI queue for more than 50 ms.
  - **Launcher not running:** `GlazeSupervisor.exe --ensure` starts `GlazeLauncher.exe --detached --ensure` from its folder,
    which opens it (about a second), like `--show`; `supervisor.log` says so.
  - **GlazeWM paused or not running:** GlazeWM doesn't take the key, so the launcher's own hotkey handles it.
  - **Without the binding (optional):** GlazeWM's hook takes the key first and queues it, so while GlazeWM is busy the
    presses arrive late and bunched (seen as late as minutes, then several at once). Leave the Alt+Space keybinding out
    (comment it out, then `glazewm command wm-reload-config`) and the launcher's own `RegisterHotKey` opens it directly;
    the trade-off is that Alt+Space then can't start a launcher that isn't running (GlazeSupervisor still restarts it
    after a crash, and the Start menu's GlazeLauncher starts it). The binding mode can stay; it's unused. Uncomment and reload to switch back. The log tells the two
    paths apart: through GlazeWM, `shown on ws N` follows a `signalled: show` line; through the hotkey, it stands alone.
    Smoke-Check then warns that the launcher's own hotkey takes Alt+Space (it fails only if the launcher hasn't
    registered it either); it ignores commented-out lines.

  The mode is turned off by the same key press, so GlazeWM's other keys keep working (while a mode is active, GlazeWM
  only honours that mode's keys; the `escape` binding is a way out if it ever stays on).
- **Opening speed** (2026-12-15): about 30–80 ms from the signal to the first frame when warm. The window in front is read on
  a worker thread without sending it a message (`InternalGetWindowText`, the exe path from the process), waited for at
  most 30 ms; a late read adds its rows when it arrives. An open or close of 100 ms or more logs `slow show:` / `slow
  hide:` with each step's milliseconds (front, monitor, settings, refresh, place, show, foreground, log, render), the UI
  thread's CPU time (much less than the total means it waited: disk, paging, another process) and the page faults;
  `debug:showtiming` logs the latest either way. 3 s after start and after the session is unlocked, at idle priority,
  the launcher lays out and draws its home screen while hidden (`warmed up (start|unlock)` in the log), so the first open
  doesn't build the window: 290–330 ms before, 100–140 ms after.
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
  respects Windows' animation setting, and `accessibility.reduceMotion` turns it (and the open slide) off on its own. At its right the row says what Enter does there (`↵ Open on ws 21`,
  `↵ Switch to ws 31`, `↵ Focus`, `↵ Move to ws 13` with `@3`); the space for it is reserved on every row, so selecting
  a row doesn't re-trim its title.
- **↑ ↓ and Tab / Shift+Tab wrap around** in the results and the action list: ↑ on the top row goes to the last, ↓ on
  the last goes to the top. Page Up / Page Down move 8 rows and stop at the ends.
- **Ctrl+J and Ctrl+N move down, Ctrl+P and Ctrl+U up** (from the older launcher, Ctrl+U as in vim; `navigation.emacsKeys`,
  on by default), wrapping like ↓ ↑, in the results, folder browsing, Help and the Ctrl+K list (its submenus, text-entry
  levels and checklist too).
  Ctrl alone: Ctrl+Shift+N, Ctrl+Shift+U, AltGr+U and the like do nothing new. Ctrl+K still opens the actions. No action
  and no other key used these chords; a plugin can't declare them (docs/plugins.md).
- **Find a launcher setting.** Type `turn off preview`, `enable projects`,
  `disable tab search`, `keep clipboard after restart`, `manage plugins` or `reduce motion` in All, Commands
  (`>`) or F1. Enter on **Launcher settings › …** opens the page and highlights the control. Review and change
  it there. This works even when the feature is off. Try `show hints again` to restore dismissed hints.
  The Commands switch and its row count in All apply to these jumps. F1 and the Settings box work independently.
  The `$` scope still finds Windows Settings and Control Panel.
- **Browse switches in F1.** Type `turn off` or `disable` to see enabled settings first. Type
  `turn on` or `enable` for disabled settings first. Each row explains the switch and shows its current state.
  Keep typing to narrow the list, for example `turn off pre`. A named match stays first even if it already has
  the requested state. Enter opens the control for review. The list includes 50 preferences, the current
  Present mode switch and 16 additional providers. Clipboard history appears once.
- **F1 is Help** (also the Help button, and the `help` command: `help`, `tips` or `shortcuts` in All or `>`; roadmap D3;
  `MainWindow.Help.cs`, `HelpSearch.cs`): a view over whatever is on screen, searched with everyday words ("move current
  window", "nickname", "zip", "timer", "launcher width"). It reads questions the way people ask them (roadmap S2,
  `FeatureMatcher.cs`): "send this program to another desktop", "move to monitor two", "bring that window here",
  "paste without formatting", "how do I keep a window above the others" find their feature first, in any word order and
  form, with question filler ignored, a number as a number, "here" against "another", and one typo in a word of five or
  more letters ("transfre", "clipbaord"). A recognized settings request gets its own first row. The everyday
  matches follow, then any remaining plain-word matches. `clear clipboard history` opens the existing command
  choices with confirmation. If clipboard history is off, Help opens its switch.
  Its first row is **Keyboard shortcuts** (the `!` list); with an
  empty box it lists a few features for what was selected, then every feature by area (Windows, Workspaces, Search and
  results, Files and folders, Browser, Clipboard, Settings, The bar, Keys, Plugins), each with its example and key.
  `#`, `??`, `@3` and `*` are just characters there. Enter only **prepares** a feature, never runs it: a scope with text
  ready (`?*.zip`), the `#` list or the selected result's Ctrl+K at that action, the settings window on that control, or
  the Keys list; for the bar it shows the steps. A feature that's off says why (and which setting). F1 again or Esc puts
  back exactly what Help came over: the scope, the text and caret, the selected row, an open action list with its
  submenus and filter, a folder being browsed. Nothing in Help changes a setting, runs an action or asks a plugin.
- **"How to…" in All** (`search.featureSuggestions`, **off by default**; Settings › Search & ranking › Help in All;
  roadmap S3, `FeatureOffers.cs`): when what you type reads like a task ("send this window to the other screen") and
  nothing ordinary matches it well, one **How to: Move a window to another monitor** row comes last, saying what it
  matched and showing today's syntax (`#monitor`). Enter, a click or → opens Help over the search with your text and that
  feature selected; Esc or F1 brings the search back as it was. It never comes above a result, never takes Enter from one
  (a result that arrives late takes the selection, and one that matches every word withdraws the row), runs nothing, and
  replaces "Try *…" rather than joining it. Never for one word, `*`, `@N`, file filters, paths, URLs, math or other syntax,
  your alias, a pinned or latched result, "don't …", or a question asking for both directions. Off by default until it
  meets the benchmark's quality gate (Tests › Feature-search benchmark).
- **This window, Actions and Help buttons** (`home.discoveryButtons`, on; Settings › Appearance; roadmap D2): a fixed
  **This window #** chip left of the scope chips (outside their scrolling and Ctrl+Tab) opens the `#` list of the window
  that was in front; Back returns to the query, scope and selected row you had. At the bottom, **Actions Ctrl+K** (left;
  "Actions +4 Ctrl+K" counts the actions without a key; in the action list it reads "Esc Back" and goes back) and
  **Help F1** (right). They are real buttons for the mouse and screen readers but never take keyboard focus, so typing
  stays in the search box and the first row stays selected. With them on, the footer leaves out its own "Ctrl+K" part.
  Off: the chips and the drawn key hints only, as before. This window shows only while the `#` list is on.
- **One key table** (`LauncherKeys.cs`): every key the launcher handles inside its window is one entry there, with the
  launcher state it needs. The key handling asks it what a key does, the "Inside the launcher" part of the Keys list is
  generated from it (with each plugin's declared shortcuts after it), and the footer's fixed parts come from it. The
  chords results' actions use are named once in `Chords` (Ctrl+↵ second action, Ctrl+Shift+↵ administrator, Ctrl+W close,
  Ctrl+Delete remove…). GlazeWM's own keys are all Alt or Alt+Shift (the installer's config; a hand-edited one may add
  Alt+Ctrl+Shift), so none of the launcher's Ctrl chords clash.
- **One hint at a time** (`Hints.cs`). The footer teaches `@free` on app results and in
  Open windows and Tabs. Hold Ctrl to see result numbers. The first-run tip is independent, so F1 and Ctrl+K
  no longer switch off other hints. An explicit off setting still wins. Settings › Home screen can reset hints.
  Each shortcut retires after use and becomes eligible for a reminder one day every 45 days of inactivity.
- **F1 › What’s new** lists untried features above Suggested. Search `what's new` to see all four again,
  or `what's new number` to narrow the list. Enter prepares the search or opens a setting.
- **First-run tip** (`home.keysTip`, on until used; `KeysTip.cs`): a row on top of the home screen, "Tip: F1 is Help (every
  key, and what the launcher can do), Ctrl+K acts on a result". It never takes the first selection, so Enter still runs the first recent item; ↑ reaches
  it and Enter opens Keys. F1, Ctrl+K, the Keys scope, or Ctrl+K › Hide this tip turn the setting off; Settings › Home
  screen › Keys tip shows it again. There's still no default `cheatSheetHotkey`: every candidate clashes (F1 is every app's
  help, Win+F1 Windows' help, Alt+F1 VS Code's accessibility help and Excel's chart, Shift+F1 and Ctrl+F1 Office keys,
  Alt+Shift+… starts Windows' keyboard-language switch, Ctrl+Alt is AltGr), and Alt+Space then F1 is two keys anyway.
- **Screen readers** (Narrator, NVDA): the search box is "Search" (the placeholder is its help text); every row reads its
  title, subtitle, workspace badge in words ("open on workspace 3", "this workspace") and a cheat-sheet row its keys; a
  section header reads "Top hit section"; the footer and the Enter hints read their keys as words ("Enter Open, Ctrl+K
  actions"). Focus stays in the search box, so a hidden polite live region reads a new list's count and selected row
  ("16 results. Notepad, Application") and each row ↑ ↓ moves to, 250 ms after the last change
  (`accessibility.announceResults`; raised only while a screen reader listens). `Accessibility.cs`.
- An **empty query** lists recent items for the current workspace ("Recent"; browser favorites too with `home.favorites`), then up to four files and folders you
  opened anywhere ("Recently opened": Windows' own Recent items, `%APPDATA%\Microsoft\Windows\Recent`, with when you opened
  them), then every open window (other workspaces first, "Open windows") as a window switcher. The Files scope (`?`) with
  an empty query lists all of the recent ones (up to 40). GlazeIndex's `recent` request isn't used for this: the files that
  change most are app data (Steam manifests, torrent state, saves, build output), not what you opened.
- **Recognizing results.** Hover the small shape beside a subtitle to see the category name. Each of the
  24 categories has its own shape. The mark follows the result into Top hit and stays visible when Ctrl
  replaces the main icons with numbers. Apps have a purple grid and a full-size icon. Specific windows
  have a blue frame around the app icon and a window mark. Browser tabs have a mint tab, Explorer tabs
  a gold outlined tab, and closed page aliases a globe. Browser and profile badges stay in place.
  Even in the same section, files and folders have separate marks, as do Windows and launcher settings.
- **Sections:** with text in the All scope, the best match comes first under "Top hit", then a section per kind, by
  default in this order: Windows (5 rows), Apps (4), Shortcuts (4), Browser tabs (3), Favorites (3), Explorer tabs (3), Commands (3), Settings (3), Files and folders (5), Keys (0 by default: keys show only through `!`), Clipboard (0 by default), then the plugin searches. The order is a setting
  (Settings › Search & ranking › Order in All, `search.sectionOrder`); it moves only the sections, not the top hit. A section with more ends in a
  "Show all N …" row ("Show more files and folders" for files, whose total the launcher doesn't know); Enter or → on it
  switches to that scope. Each header names its prefix at the right (`? for all`). ↑ ↓ skip the headers. The sizes, which
  providers search at all, and the home screen's sizes are settings (Settings › Search & ranking and Home screen). Each section is
  ranked on its own (better tiers first), so loose matches only fill rows a section would otherwise leave empty, and a
  provider with many loose matches never pushes another's strong match off the list; the top hit is the single best.
  **Top matches** (2026-12-12): when the top hit is a browser tab, or a desktop app or window, matched by its own title,
  a match of the other family on the same title word comes second under a "Top matches" header (`GitHub Copilot` the
  desktop window and `Copilot` the Edge tab), so typing on never buries it under earlier sections or past its section's
  rows. The same word: the word the typed text starts ("cop" → "Copilot" in both), or for a looser match ("coilot",
  "pilot") the one word holding every matched letter; "Copy" isn't "Copilot". The other row's match must be as good as
  the winner's (a word-start match needs a word-start match). While you type on, it's the winner just displaced, then
  the one shown second before, so a winner that flips (a latch for "cop") keeps the pair; otherwise a running window or
  an app with an open window before one that isn't running, then the word nearer the title's start, then the usual
  order. It leaves its section and takes one of its rows; the "Show all N" count still includes it. Nothing moves when
  it's already second, and the winner, Enter, pins, the latch and the top-hit hold are unchanged. Only plain text of two
  or more letters (no `*`, `@N`, file filters or paths), never a window of the tab's own browser, never from a section
  of size 0; no score bonus, nothing stored. Browser tab titles (built-in and the extension's) matched letter by letter
  stay in All, in the lowest tier, as window and app titles do.
  Only each section's best few are kept while ranking (not a full sort of every match), which keeps a one-letter query
  with thousands of matches fast.
- **Scopes and prefixes:** a chip strip under the search box: All · Apps `.` · Windows `<` · Tabs `^` · Files `?` · Env `%` ·
  Commands `>` · Settings `$` · Calculator `=` · Keys `!` · Clipboard `"` · Recent searches `;` · Processes `&` (PowerToys Run's keywords where they fit, `$` and `=` included; `>` lists commands, as in VS Code; `^` for tabs, which PowerToys
  lacks; `!` for the keyboard-shortcut cheat sheet; `"` for clipboard history, as in "quoted" text; `%` for environment variables, as Win+R writes them; `;` for recent searches, since PowerToys' `!!` can't be one; `&` for running processes, as a shell's background job). Typing a prefix first in the All scope
  switches to it and the character leaves the box; Ctrl+Tab / Ctrl+Shift+Tab cycle the chips; a click
  on a chip works too; Backspace in an empty box returns to All; opening the launcher starts in All. **When the chips don't
  fit** (plugin chips added), the row scrolls sideways (`ChipScroll.cs`, `MainWindow.Scopes.cs`): the mouse wheel over it
  scrolls it, the selected chip (Ctrl+Tab, a typed prefix, a click, opening in a scope) is always brought into view with a
  little room from the edge, and a fade with `‹` or `›` shows only on a side where chips are hidden (a click on it pages
  that way). No scrollbar, and the row never takes focus. When everything fits, the row is as before. Windows (`<`) covers
  windows, browser tabs and Explorer tabs; Tabs (`^`) covers both kinds of tab and browser favorites; Files (`?`) covers
  files, folders and the shortcut folders' contents. In a scope, everything matching is one ranked list, and an empty query lists all of it (all
  apps, all commands, all windows and tabs; Files lists recent files, the known folders and every shortcut). The Files scope asks the index
  for 60 results instead of 12. In a scope a typed `.` is literal, so `?.gitignore` searches files for `.gitignore`; a
  `?` right after the Files prefix is web search (below). Reserved for later providers, with PowerToys' meanings: `_`
  Terminal profiles, `{` VS Code workspaces. (`!!`, PowerToys' history, can't be a prefix now: `!` opens Keys; recent
  searches are `;`.)
- **Processes `&`** (`search.providers.processes`, on; rows in All 0, so it shows only after `&` or its chip;
  `ProcessSearchProvider.cs`, `ProcessTable.cs`; design agreed with the user 2026-12-23): the launcher as Task Manager. One
  row per program (`msedge.exe`, `23 processes`, CPU and memory summed; `processes.groupByExe`, on) or per process (off);
  the subtitle has `PID 4321` (or the count), `administrator` / `another user` / `no access` / `protected` where they
  apply, the window title and the exe path; the chip at the right is CPU (share of the whole PC since the sample before;
  `–%` until there are two) and memory (private working set, Task Manager's Memory column). With nothing typed the
  busiest come first, then the most memory; typed text matches the name and the window title (busier first among equal
  matches), and a typed PID (`&4321`) lists that one process first. Only this user's processes in this session unless
  `processes.showAllUsers`. **Enter** switches to its window (GlazeWM's, on the current workspace first) or, with none,
  opens its actions. **Ctrl+Delete** arms End process (End all N instances on a program row; the row turns red: "Press ↵
  again to end notepad.exe"), and **↵** then ends it; any other key cancels. Ending is `TerminateProcess` after checking
  the PID still has the same start time, so a reused PID is never hit. A refusal (elevated or another user's process:
  this PC has no administrator rights) shows on the row for 4 s; the launcher stays open and the list redraws without
  what ended. **Protected** (listed, no End, a muted row says why): the launcher, GlazeSupervisor, GlazeWM, Zebar and its
  collector, GlazeIndex, the browser host, and Windows' own (System, csrss, winlogon, services, lsass, svchost, dwm,
  sihost, ctfmon…). `explorer.exe` gets **Restart Windows Explorer** instead (↵ twice; started again after 3 s if Windows
  doesn't). **Sampling:** one `NtQuerySystemInformation(SystemProcessInformation)` call (the collector's offsets), on a
  background thread: a baseline when the launcher opens (no process is opened), then every `processes.refreshSeconds` (2;
  0 = once per open) only while the list is shown (each redraw asks for the next; it stops 1.5 s after the list goes);
  exe, owner and elevation are read once per process (limited query rights) and kept. Typing never waits for it. Process
  rows learn nothing (no frecency, pins, aliases or pick log).
- **Web search `??`** (`search.providers.webSearch`, on: it shows only after `??`; `WebSearchProvider.cs`): as in
  PowerToys Run. The first `?` picks Files, the second makes the rest a web search: one pinned row, "Search the web for
  “words”" (`www.bing.com · opens in your browser`); Enter opens `search.webSearchUrl` (Bing by default, `{query}` replaced
  by the URL-encoded words) in the default browser, Ctrl+K › Copy search address. Nothing is sent while typing (no
  suggestions, icons or lookups), and GlazeIndex isn't asked for "?words". Off: `??words` searches files as before. The
  home footer says `?? web`.
- **The window in front (`#`; `FrontWindow.cs`, design agreed with the user 2026-12-07):** the launcher remembers the
  window that was in front when it opened (not the desktop, the taskbars, Start or its own windows). `#` typed first in All
  opens that window's action list directly (the Ctrl+K list, the crumb showing its icon and title; the rest of the text is
  the filter): `#` ↵ opens Move to workspace ›, `#3` ↵ moves it to workspace 13 (or type `#@3`),
  `#float`, `#top`, `#close`. Esc (or ← with an empty filter) goes back to All with an empty box. With nothing in front the
  list has one muted row saying so. **Alt+Shift+0–9 with the launcher open** moves that window (and closes the launcher),
  as the key does when the launcher is closed; before, it found the launcher in front and only switched workspace.
  **`@N` alone** shows a second pinned row, "Move notepad to workspace 13", under "Go to workspace 13" (Enter on the box is
  unchanged; ↓ ↵ moves it, Shift+↵ stays), unless the window is already there. **Home row** (`frontWindow.homeRow`, off by
  default): a "This window" row pinned at the top of the home screen (its title, `This window · notepad`, its workspace
  chip, `· 3 selected` for Explorer); Enter opens its actions, then `@` lists destinations. `frontWindow.enabled` (on) switches the
  first three off; the home footer then drops `# this window`. Its actions are under Result actions.
  **Search inside this folder** (roadmap W1): over an Explorer window on a local folder, the `#` list has this row after
  the selection's rows. Enter runs nothing: it opens the launcher's folder browsing at that folder (the crumb shows it,
  its full path in the crumb's tooltip, the box says "Search inside this folder…"), where typing searches the folder and
  everything below it (see Folder browsing); a folder deleted meanwhile says so in the footer. Esc comes back to the `#`
  list on that row. Ctrl+F (or the crumb's ✕) searches the same text in all files instead. Not offered for a share or a
  shell location (This PC), which GlazeIndex doesn't index. Help finds it (`search inside this folder`).
  **Review links** (`reviewLinks`, Settings › Browser & tabs, empty by default; roadmap W6): each line pairs a review
  page's address prefix with its local checkout (`https://github.com/owner/repo/pull/ => C:\src\repo`). Over a browser
  whose tab in front is under such an address (the extension's tab in front, or the address bar the launcher read),
  the `#` list has **Focus local checkout**: the editor window whose plugin says it has that folder open (VS Code
  extension 0.2.0, `project` capability), a list when several do, **Open local checkout with ›** when none does, or a
  muted "not found" when the folder is gone. Over that editor's window, **Back to review** switches to each live tab
  under the address (the extension's own Switch to tab). Addresses match by scheme, host (any case), port and whole path
  segments; folders when equal or one holds the other. Only the user's own links are used: nothing is guessed from names
  and a page's content is never read (`ReviewLinks.cs`). Help: `go from the pull request to my local checkout`.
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
  hide, so arrowing quickly doesn't flicker. It never takes focus, and clicks go through a window's preview.
  A **clipboard entry** (`"`, with `preview.clipboard` on) shows its content in the same frame and place: the caption
  says `Text`, `Formatted text`, `Image 1920×1080` or `3 files` over the row's subtitle; text shows its first 200 lines
  (at most 20,000 characters) with "First 200 of 1,234 lines" under it, in a monospace font when it comes from an editor
  or terminal or looks like code (indented lines, `;` `{` `}` line ends, many brackets); an image shows larger (decoded
  at most 1,440 px wide); files show the first 30 paths and "+ N more"; a rich entry's RTF (up to 512 KB) renders as a
  white page through WPF's own RTF reader, and an entry with only HTML shows its plain text with "Formatted (HTML): shown
  as plain text" (HTML is never rendered: no scripts, nothing loaded from the network). The preview's height follows the
  content. It's loaded off the UI thread only when the row is previewed (the database and the image file).
  **The text takes the mouse** (2026-12-16): drag to select, double-click a word, triple-click a line, Shift+click to
  extend, the wheel scrolls (Shift+wheel sideways when lines don't wrap). The launcher keeps the keyboard throughout (the
  preview is never activated), so typing still goes to the search box and Esc closes as usual. **Ctrl+C** copies the
  selection as plain text, exactly the entry's characters (when the search box has no selected text), and Ctrl+K lists
  **Paste selection** and **Copy selection** (`clipboard.pasteSelection`, `clipboard.copySelection`) while there is one; a
  new row clears it. The words typed are **highlighted** as in the result rows (the clipboard search's rules: the whole
  text everywhere, else each word), and the preview scrolls to the first one when it's out of sight. Long lines **wrap**
  (code too; `preview.wrap`, on by default; off: one row per line and a sideways scroll bar). An RTF page selects and
  highlights the same way and copies as plain text.
  **An image shows large** with **Space** (in an empty search box), **Ctrl+Enter** (its View large action,
  `clipboard.viewImage`) or a click on the preview's image: over the launcher's monitor with a dim backdrop, fit to the
  screen (a smaller image at actual size), with its size, the program and the zoom in a caption. Wheel (around the
  pointer), + and − zoom, 1 is actual size, 0 fits, arrows or a drag pan, and Esc, Space, Ctrl+Enter or a click outside
  the image close it, back to the same row. It never takes activation either: the launcher hands it the keys.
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
  All and Tabs match the visible subtitle, so `chro` finds Chrome tabs by the browser label as well as by tab title or
  URL. Every tab from a recognized Chrome profile has that profile's name and a small badge above the browser icon.
  The launcher matches the extension connection to a browser window using its existing window reference, then reads the
  local avatar Chrome uses. If the photo is unavailable the badge shows initials. If two connections share a browser
  process and a profile can't be identified, that connection gets a numbered badge. Older extension builds send the
  same window reference and work with these badges.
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
  and not shown when no provider was searched at all. Neither the row nor the footer's `* any order` shows in Files (whole
  words already match in any order there) or for a query with file filters (`*.zip`, `ext:`, `sort:`, `in:`, `file:`,
  `folder:`). Files stay strict (whole words in any order, never
  letter by letter; the `*` isn't sent). A plugin's query search gets the text without the `*` and `"loose": true`.
  `*` can't be a plugin's prefix.
- **Windows actions (`search.providers.windowsActions`, on by default; in `>` and All's Commands section, subtitle
  `Windows`):** Lock, Sleep, Hibernate, Shut down, Restart, Sign out, Turn off screen, Lock and turn off screen, Open
  Recycle Bin, Empty Recycle Bin, UEFI firmware settings. Only the last needs administrator rights. They match by name or by other words for them (`shutdown`, `power off`, `turn off`, `reboot`,
  `log off`, `screen off`, `trash`…; a word that matched shows in the subtitle, `Windows · reboot`); in All only real
  word matches count (no loose subsequence), so one never becomes a top hit by accident. Aliases and frecency work as for
  the other commands (usage key `cmd:win:<id>`).
  - **A second Enter:** Shut down, Restart, Sign out, Sleep, Hibernate, UEFI firmware settings and Empty Recycle Bin. The first Enter turns the
    result row red and it reads "Press Enter again to shut down"; the footer says `↵ again to confirm   any other key
    cancels`. The second Enter on that row runs it. Any other key (Esc only cancels; the launcher stays open), moving the
    selection, a new query or scope, or the launcher closing cancels. Late results (a provider refreshing) keep the same
    row armed. A mouse click is an Enter (click twice). Shortcuts never run them. Lock, the screen ones and Open Recycle
    Bin run at once.
  - **Sleep** uses S3 sleep (`SetSuspendState`) where Windows offers it. On a **Modern Standby** PC (S0 low power idle,
    no S3; `SetSuspendState` fails there) it turns the screen off, which is how Windows enters that standby. It's hidden
    when the PC has neither. **Hibernate** shows only while hibernation is on (`IsPwrHibernateAllowed`, checked on each
    open). **Shut down** is like the Start menu's (a hybrid shutdown when Fast Startup is on); shut down, restart and
    sign out ask every app to close (no force), so an app with unsaved work can stop them with Windows' own screen.
    The launcher saves its usage (`ranking.db`) first.
  - **Empty Recycle Bin** shows what's in it (`Windows · 53 items, 375.4 MB`, read on each open) and does nothing when
    it's already empty. Windows doesn't ask again (the second Enter was the confirmation); its progress window stays.
  - **Turn off screen** waits half a second (so the Enter key's release doesn't wake it) and sends `SC_MONITORPOWER` to
    the launcher's own window. **Lock and turn off screen** locks, waits a second for the lock screen, then does the same.
  - **Open Recycle Bin** opens `shell:RecycleBinFolder` in Explorer; its row says what's in it, as Empty's does.
  - **UEFI firmware settings** shows only on a PC that started from UEFI (`GetFirmwareType`). Windows lets only an
    administrator set the firmware's boot flag, so after the second Enter it runs `shutdown /r /fw /t 0` through the UAC
    prompt (as PowerToys does); declining it does nothing. The launcher saves its usage (`ranking.db`) first. Words: `bios`, `uefi`,
    `boot menu`.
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
    clear; aliases work), and buttons on the Settings window's Clipboard page. **Kept (pinned) entries stay.**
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
    the usage store (`ranking.db`) or its pick log for an entry.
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
- **Recent searches (the `;` scope;** `search.providers.recentSearches`, on by default; `RecentSearchProvider.cs`, design
  agreed with the user 2026-12-23): what you typed before opening a result, so you can find a search and run it again.
  - **What's recorded:** only a typed search that led to a result action that worked and counts as a pick (the same point
    the learned order records one, `Actions.Commit`): not the home screen, a bare `@N`, the `#` list, folder browsing, the
    workspace picker, an action that failed or was declined, or a NoUsage action (Close, Copy path, Open file location,
    the calculator's copy). The box's text as typed is kept (`*` and `@N` included; the prefix is the chip) with its
    scope, the result it opened and its title, when and how often. **Never recorded:** searches in the Clipboard (`"`)
    and Env (`%`) scopes and in `;` itself, a clipboard entry, calculation or variable an alias found in All, private
    browser results and results without a usable profile (`NoHistory`), anything while Present mode's Private launcher
    view is on, and anything while the switch is off.
  - **The same search again** (case and spacing aside, in the same scope) is one entry: it moves to the top, counts once
    more and remembers the result it opened this time. The newest `search.recentSearchesKeep` (200) are kept.
  - **The list:** an empty `;` lists them newest first; typing matches the search's text, or the title of the result it
    opened (`notepad` finds `np`), newer ones winning a tie. A row shows the text and `Files · report.docx · 3× · 5 min
    ago` (its scope, the result it opened last, how often, when), with a clock mark. Not in All unless
    `search.sectionSizes.recentSearches` is above 0, and not on the home screen unless `home.recentSearches` is.
  - **Enter searches again:** the launcher switches to the search's scope (All when that scope isn't offered now, e.g. a
    plugin that's gone) and puts the text back in the box, caret at the end. **Ctrl+Enter** (Open *result* again) does
    the same, then runs the result it opened last time once that search shows it (by its ID, waiting up to 3 s for late
    providers; typing or closing cancels; if it never shows, the search stays on screen). That pick is recorded again.
    Ctrl+K: Copy search text, **Remove from recent searches** (Ctrl+Delete), Clear recent searches (↵ twice). Until Open
    again is first used, the footer's hint says "Ctrl+↵ opens what this search found last time" (`Hints.OpenAgain`).
  - **Clear:** "Clear recent searches" under `>` and in a row's Ctrl+K (↵ twice), or Settings › Search & ranking ›
    Recent searches › Clear recent searches… Erase ranking history doesn't touch them, nor they it.
  - **Stored** in `search-history.db` in the data folder (SQLite, readable by this Windows account only like
    `clipboard.db`, deleted rows overwritten with `secure_delete` and the WAL checkpointed after each delete), read once at start and written in the background.
    Turning the switch off stops recording and hides the chip; the history stays until cleared. Not encrypted.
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
  **Capabilities** (2026-12-12, roadmap W3; plugins.md › Capabilities): a plugin may also send exact identities (a page's
  URL with an opaque browser-profile key, a file's full path), the item the user brings to the front (`item/activated`,
  checked against the connection's current list, in memory only, for the coming return-to-the-exact-tab work), how a
  focus request ended (`closed` or `refused` fails the action), and its window's folders. The browser extension and the
  VS Code extension from 0.2.0 do; older ones work as before.
- **Combine duplicates** (`search.combineDuplicates`, off by default; Settings › Search & ranking; roadmap W5): in All,
  an open row and exactly one other row for the same exact place show as one: an open tab and the favorite for the same
  page in the same browser profile (the tab gets a `★` in its chip), or a file open in an editor tab (a plugin with the
  identity capability) and the same file from file search. The open row stays: Enter switches to it, and Ctrl+K lists
  its own actions, then the other's, each saying whose (`favorite`, `file`) and counting for that one when used. Only
  exact matches (`Destinations.cs`): the address bar's or the extension's URL, never a History guess, in a profile that
  was told apart (scheme and host case aside; path, query order, port and fragment as they are), or a local full path.
  Two tabs or two favorites of a page, another profile, an alias, a scope and the home screen show the rows as before.
  A row selected (or held on top) when its partner arrives stays selected as the combined row.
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
  `my-app-notes.txt`, which matches as whole words too), then a concrete open window on another workspace, then open windows on the current workspace, then app and command results. Provider priority and a bounded usage boost refine the order within each group.
  **Provider priorities** (added to the score inside a tier; pinned by `RankingTests`): browser tabs 72, Explorer tabs 70,
  favorites and shortcuts 60, windows 24, known folders 16, apps 12, plugins 10, everything else 0. So on an equal match a
  tab, favorite or shortcut named like an app comes first: it's the more specific thing (a page, a document) the same word
  names. **Letter-by-letter matches in All:** tabs, favorites, shortcuts, keys, Settings pages, Windows actions, the
  clipboard, environment variables and plugins drop them in All (`SearchContext.Hides`; long titles and URLs match almost
  anything that way); apps, windows, known folders and launcher commands keep them on purpose (short names, typed as
  abbreviations: `vsc`, `ntpd`). Every scope shows them. **Ties:** typed text uses one order (tier, title before subtitle,
  starts with the text, open windows, score, use, title, ID); the home screen's Open windows go by workspace (other
  workspaces first with `search.openWindowsFirst`) then title, its Recent by score, and a scope's empty list by open
  windows, then score, workspace and title.
  **Files in dependency and build folders come last** (Search & ranking › "Rank files in dependency and build folders
  lower", on by default; `BuildFolderRule.cs`): a file index result with `node_modules`, `bin`, `obj`, `.git`, `dist`,
  `build` … above it ranks after everything else that matches, before the tier, so `cot` gives the GitHub Copilot window
  as the top hit, not `node_modules\…\Cottage.js`; it still shows under Files, after the ordinary files. Only a pin or a
  latch for the typed text beats it. Typing the folder's name (`node_modules`, or 4+ letters it starts with: `node`), an
  `in:` filter, a typed path, an alias or a `sort:` order keep them as usual. Apps, windows, shortcuts and favorites are
  never affected (an app in a `bin` folder ranks as before); Ctrl+K › Ranking says "In a node_modules folder: ranked lower".
  **Rank a result lower or higher** (ranking adjustments, `search.rankAdjustments`; `RankAdjustments.cs`): instead of
  hiding a result, Ctrl+K › Ranking › **Rank lower**, **Rank higher**, **Always last** or **Reset rank** moves it by whole
  match levels in every typed search (All and the scopes; not the home screen, an empty scope or a `sort:` order). The match
  level is compared before any score, so points alone couldn't put the exact "Outlook" app below "Mail - … - Outlook": one
  level lower puts a result below everything that matches one level worse than it (an exact name below whole-word and
  prefix matches), one higher above everything one level better; −8 (Always last) puts it after every other match, +8
  (Always first, in Settings) before every other. Each press of Rank lower is one more level (−1 … −7). A window counts as
  all windows of its app (`win:msedge`) and a tab as all tabs of its site in that browser profile (built-in and extension
  rows alike); every other result by its own key. Private results can't be adjusted. A Pin first for the typed text still
  wins; a learned latch doesn't lift a result ranked lower. Learned usage still orders results inside their moved level.
  The row's tooltip and the Ranking line say "1 level lower (your ranking setting)". Settings › Search & ranking › Ranking
  adjustments lists them. Reset learned ordering and Erase ranking history keep them (they're in settings.json). The
  footer hint "Ctrl+K › Ranking ranks a result lower or higher" shows once after you move the selection below the top
  result in a typed search. Example: for "outlook" to give the web mail favourite or tab, rank both "Outlook" and
  "Outlook (classic)" lower once (the classic app also starts with the text).
  **The order learns from what you pick** (Search & ranking › "Learn from what I pick", on by default; `UsageStore.cs`).
  Only an action that worked counts: one that fails, is cancelled, finds its window or tab gone, or whose UAC prompt is
  declined adds nothing to the scores, the typed-text picks or the pick log; an action the launcher waits for (a plugin's)
  counts once its follow-up (focusing the window) worked and the launcher wasn't closed meanwhile (2026-12-12):
  - What you pick for what you type is remembered (the first 12 characters, lower case; 21-day half-life). While you
    type `t`, a pick made for the same text counts fully, one made for a longer text starting with `t` counts √(|t|/|q|),
    and one made for a shorter start of `t` counts half. A pick you had to move down to counts 1.5, one already first 1.
  - How often and how lately you used each result fades by kind: apps, commands, settings and favorites over 30 days,
    files and Explorer tabs over 14, windows and browser tabs over 2. A window counts by its title and a tab by its page,
    with the whole app or profile-specific site behind it at half weight, since their titles keep
    changing. The workspace you used it on still counts.
  - The boost is `min(30, 12·s(S/Kp) + 6·s(W/Kp) + 25·s(A/3))` with `s(x) = x/(1+x)`, where `S` is the result's use,
    `W` its use on this workspace, `A` the typed-text picks and `Kp` a normal amount of use for its kind (the median of
    the kind's 20 best), so a kind you use all the time (tabs) can't swamp one you use now and then (apps). It only acts
    inside a match tier (the tier is compared first), at most about 30 points of match and provider priority.
  - **Latch:** picked 3 times for the same stored query key (and still fresh, about a month), a result comes first for that
    text even above a better tier; `ca` still finds the rest as before. **Pin:** Ctrl+K › Ranking › Pin first for 'ch'
    keeps it first until unpinned. For 12 or more UTF-16 units, the stored prefix also has a salted hash of the full
    normalized text. Only an exact identity can force first place. Old 12-unit keys can give partial credit.
    Search & ranking can review and retire those older pins. Pin again with the full query to restore a preference.
    Explicit file date and size sorts take priority over pins, latches and usage. Ranking explains that exception.
    A pin beats a latch and works with learning off. See the [release audit](audits/8b42967/README.md).
  - Ties go to the more used result, then the title. Off, the older boost applies: `min(4·S, 12) + min(8·W, 24)`, and
    no new query pairs or diagnostics are collected. Private browser results and those without a usable profile
    bypass ranking storage. Identified tabs use hashes of browser, profile and page (including fragments) or title.
  - **Ranking statistics.** Search for `ranking stats` or `ranking report`, use F1 › Ranking statistics,
    or open Settings › Ranking statistics. The page reads local totals on entry or Refresh. It never turns
    on collection. Settings › Search & ranking contains the optional diagnostics switch and a link back.
    The home installation has diagnostics enabled as of 2026-12-19. The default remains off.
    The page and `debug:ranking-report` separate typed and empty searches. First and top-three rates exclude
    unknown ranks. Extra characters count the text added after the chosen result took first place for good,
    including pasted characters. Only first-place picks with a valid starting length contribute.
  - **Comparing the same pick.** With learning and diagnostics enabled, the launcher ranks the same typed
    candidates using both scoring rules. Each keeps its own previous winner and alternative. Both honor
    pins, explicit sorts, duplicate merging and list limits. Providers run once and the learned order stays
    on screen. Positions follow the Ctrl+number rules, extended beyond ten rows. When first place changes,
    the old winner can remain in the top three, fall further down the list, stay below the display limit or
    disappear from the candidates. Longer searches and same-text refreshes have separate counts.
    See the [ranking audit](audits/launcher-learning.md) for controlled comparisons and limits.
  - **Why:** a result row's tooltip says why it's there ("Picked 9× for 'ch' · last 2 h ago", "First for 'ch': …",
    "Pinned first for 'ch'", "Opened 14× · last yesterday"); so does Ctrl+K › **Ranking ›**, which also has Forget for 'ch'
    (every learned text that lifts it there) and Forget usage (its use, its workspace rows and its texts; a second Enter).
    Settings › Search & ranking › Reset learned ordering keeps manual pins, use and diagnostics.
    Erase ranking history removes all four, including pre-upgrade pick logs. Home pins and aliases stay.
  - Clipboard entries, calculations and environment variables, and anything picked in their scopes, are never learned
    for typed text nor logged.
  **The top result doesn't jump** (`TopHold`, `SelectionHold.cs`): while you type on, the previous top result stays first
  unless another leads it by more than 3 points or matches in a better tier (or is pinned or latched); after you've moved
  the selection with the arrows, results that arrive late can't take first place at all.
  **Enter runs the row shown as selected.** Right after the query changes (300 ms, `SelectionHold.cs`), a provider that
  answers late (file search, a plugin) can add rows above but doesn't move the selection off the row you see; later
  refreshes keep a row you moved to (with the arrows, Tab, Page keys or a click, even back onto the first row) while it's
  there. Only a real move counts (`SelectionTracker`): a row a late answer pushed down isn't one you chose. An
  automatically selected "Try *…" row gives way to the first real result whenever one arrives; one you moved to stays.
  The matching characters are highlighted in result titles, including non-adjacent fuzzy matches. When a window only matches by process name, the highlight is in its subtitle. Every provider that matches text shown in the subtitle (a path, a URL, a process name, a command, a keyword) highlights it there; a file found partly through its folders highlights those words in the path. The `@N` workspace token is separate from the text match.
- **Apps:** Enter opens it. If it is already open, Enter focuses its window instead; pressing it again cycles through that
  app's windows: a fixed ring by workspace number (then name, then GlazeWM's window ID), the next one after the focused
  window each time, so every window comes once per round; with none of them focused, one on the current workspace first.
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
- **Recent windows** (`windowActions.recentWindows`, off by default; Settings › Windows & preview; roadmap W2): the
  launcher remembers the last ten windows you worked in, in memory only (`FocusHistory.cs`): a window counts once it held
  the focus for a second and the focus moved on, so GlazeWM's hops on the way to a workspace, a quick bounce, a repeat and
  the launcher's own windows (preview, focus border) never do. `<` with nothing typed then starts with a **Recent
  windows** section (most recent first, without the window you're in), then the usual Open windows list. The rows are
  ordinary window rows (live titles, workspace chip, Ctrl+K); Enter first checks it's still the same window (handle,
  process and GlazeWM id) and otherwise says "That window was closed" on the row and forgets it. Nothing is reopened or
  moved. Forgotten when GlazeWM disconnects, the session is locked or signed off, or the setting goes off; an InPrivate or
  Incognito window is never listed, and a browser window only once its profile is known. The command **Return to recent
  windows** (only while on) and Help (`go back to the window I was using`) open `<`. Typing, All, Enter on an empty box
  and Alt+D (GlazeWM's previous workspace) are unchanged.
  **Exact tabs and documents** (`windowActions.recentItems`, off by default, under Recent windows; roadmap W4): with the
  browser extension or the VS Code extension 0.2.0, a tab or editor the user brings to the front (their `item/activated`,
  plugins.md › Capabilities) joins the window visit it belongs to: the window in front when it's the plugin's process,
  or the next one within 300 ms. A tab switch in one window ends the visit of the tab before, so after reading tab A,
  then tab B, then a call, the list has B and A of that browser window; an exact tab replaces its window's plain row.
  The row shows the tab's or editor's live title (`RecentItems.cs`); Enter checks it's still listed, asks the plugin to
  bring it to the front, waits for its answer and focuses the window; Ctrl+K also has Switch to its window. A tab that
  was closed (or that the plugin refuses) says so on its row and is forgotten, leaving its window. Items are kept by
  plugin, connection, id and profile only, in memory; private tabs never; nothing is reopened.
- **Projects** (`projects.enabled`, off by default; Settings › Windows & preview › Projects; roadmap W7): a named set of
  folders, VS Code folders and web pages to come back to (`Projects.cs`, `ProjectService.cs`). **Save project…** (in
  Commands `>` and All, and in the `#` list over any window) opens a checklist of what's open now: the folders in
  Explorer tabs, the folders VS Code windows have open (VS Code extension 0.2.0, `project` capability) and the pages in
  the browser's tabs (with its extension; each page with its browser and profile). Every row starts unchecked and shows
  exactly what would be stored (a path, or address · browser · profile; never a title). Enter checks or unchecks a row
  and the list stays put (filter and row kept); **Ctrl+Enter** (or the top row, **Save checked (N)…**) asks for a name and
  saves; Esc goes back. Refused, with the reason on a muted row: a private window, an address that isn't http(s), one
  with a user name or password, one with a token-like key in its query or fragment (`token`, `code`, `key`, `sig`,
  `password`, `session`, …), a page whose profile isn't known. A saved project is a **Project: name** row (subtitle
  "Project · 2 folders, 1 page"); Enter opens its dry run: **Open missing (N)** (Enter twice), then a row per member that
  says whether it's **open** (Enter switches to it: the Explorer tab, the VS Code window, the extension's own Switch to
  tab), **missing** (Enter opens just that one), open in several places (› pick one), **unavailable** (the folder is
  gone, VS Code or the browser isn't installed, the profile no longer exists) or **unknown** (the extension that would
  tell isn't connected; not opened by Open missing, but Enter opens it on its own), then **Rename…** and **Delete
  project** (Enter twice; it only leaves the list). Open missing can only open the members confirmed as missing.
  A pending launch blocks repeats until observed open or 10 seconds after dispatch completes. It opens members one
  at a time, checking each again just before, 300 ms apart: folders as folders open (an Explorer tab with
  `folders.openIn = tab`), editor folders with `code`, pages in their browser and profile. A member that fails is named on
  Open missing the next time ("last time: 2 opened, 1 failed: …") and the run isn't counted as a use (R6); one that
  worked is. The project's usage key is `cmd:project:<id>`, so learned ordering, Pin to Home, aliases and Remove from
  Recent work as on any command, and a rename keeps them. Stored in `%LOCALAPPDATA%\GlazeLauncher\projects.json`
  (version 1; at most 20 projects of 20 members; written whole through a temporary file and read again when it changes;
  a file that isn't JSON is moved aside as `projects.json.bad-<time>` and Save project…'s subtitle says so; one from a
  newer version is read but never written). Off: nothing shows and the file isn't read. Help: `save what's open so I can
  come back later`, `reopen my project`.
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
  refreshed only when the browser wrote it) has none until the next copy. Without a guess, a background tab still matches
  by title or by the browser and profile label in its subtitle.
  **Profiles and private windows:** when the browser has several profiles, a tab row names its window's profile
  (`Edge tab (Work)`, `Edge tab (Work, active) · …`), and a private window's tabs say `(InPrivate)` / `(Incognito)`.
  The profile comes from the window's title or accessible name (Edge: `… - Work - Microsoft​ Edge`, Chrome: `… - Google
  Chrome – Work`), else the profile button's name. The reader identifies the profile once per window and decodes its
  selected local photo for the badge off the UI thread (`BrowserWindowProfile.cs`, `BrowserTabReader.cs`, `BrowserData.cs`).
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
  Explorer window GlazeWM manages, on any workspace and screen, matched by folder name, folder path, or the `Explorer tab`
  label in All and Tabs. Path and label matches are highlighted in the subtitle. A row shows the folder's icon with Explorer's icon on
  the corner chip (the generic tab badge), `Explorer tab (active) · <path>` and the workspace chip. Enter switches to the
  window's workspace, selects the tab and focuses the window; Ctrl+K adds Open shell here › and Copy path, and → browses
  the folder. They have their own "Explorer tabs" section after "Browser tabs" and show in `^` and `<`. Network folders
  never get a shell icon lookup (an unreachable server would stall it). `::{…}` locations (This PC) have the tab's
  switch and workspace actions.
- **Folders:** Search for Home, Desktop, Downloads, Documents, Pictures, Music, or Videos and press Enter to open the folder in File Explorer. Results show the Windows icon and the current user's registered path, including redirected locations. Used folders can appear in recents.
- **Folders in Explorer tabs** (optional, from the older launcher; `folders.openIn`, Settings › Files & folders › Folders). By
  default (`window`) Enter on a folder opens a new Explorer window, as before. With `tab`, Enter on any folder result
  (known folders, indexed folders, shortcut-folder folders, recents and recently opened, rows while browsing) switches to an Explorer tab already
  showing it, on any workspace (this workspace's first, then one that's shown); otherwise it opens the folder in a new
  tab of an Explorer window, picked on the focused workspace first, then a workspace that's shown, then any (switching
  there); a new window only when no Explorer window is open or the tab didn't open. **Shift+Enter** opens a new window.
  The tabs are read again at Enter, so a tab navigated away since the launcher opened isn't used. No keystrokes are
  simulated (the tab strip's Add New Tab button, then `Navigate2`). Needs GlazeWM: without it, folders open in a window.
- **Shortcut folders** (from the older launcher; `indexedFolders`, Settings › Files & folders › Shortcut folders; none by default,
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
  A fragment such as `Dragon Age Mods\Detailed Tooltips` also finds that file or folder in All and Files. Both slash
  directions work, including a single leading slash. The folder segments must be adjacent in the indexed path.
  When the words aren't in the typed order along the path, a hit ranks as a "words in any order" match instead (below
  substring), so a weak file never becomes the top hit of a loose query; each word found in the name is highlighted, and
  each word found only in a folder above is highlighted in the subtitle's path, everywhere it's in it (GlazeIndex accepts
  any folder holding it; never the drive, never filter words such as `*.zip`, `ext:` or `in:`; a path fragment marks the
  folders it named). A typed-folder search (`~ notes`) marks them in the path shown under that folder.
  Folders come first; `node_modules`, `.git`, `AppData`, `Windows` and package caches are pushed down. Results arrive a
  few ms after the keystroke without blocking typing; meanwhile the previous answer's hits that GlazeIndex would also
  return stay (every word in the path and one in the name; none for a filter query). Every answer re-renders, an empty or
  failed one too. Each text is asked again once per launcher open and after going below three letters; an answer given
  while GlazeIndex is still indexing is asked again after a second, and one while it's down after its 15 s back-off (one
  delayed look while the launcher stays open). The Files footer says "Indexing… file results may be incomplete" or "File
  index not reachable; retrying shortly" then. **Sort:** for `sort:size`, `sort:modified` / `sort:date` and filter-only
  searches (`*.zip`: biggest first) the files keep GlazeIndex's order (`effectiveSort` in its reply; worked out from the
  query for an older GlazeIndex) in Files, All (section and top hit) and a folder-scoped search (`%appdata% *.zip`);
  usage doesn't reorder them. A date sort shows the modified time in the subtitle, and the Files footer says "Sorted by
  size" or "Sorted by date modified". Name searches rank as before. Known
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
  **Ctrl+F** (or the ✕ on the crumb, whose tooltip is the full path) leaves the folder and searches the same text in Files,
  everywhere (2026-12-12). Explorer's `#` list starts browsing at its folder (Search inside this folder, above).
- **Workspace picker**. Type `@` in All to choose a workspace to visit. Type `chrome @`
  to pick where to launch Chrome, `<chrome @` to move a running window or `^github @` to move a tab’s
  **whole host window**. Only managed windows can move. A tab provided by an extension needs a known host
  and window actions enabled. `#@` targets the window in front before the launcher opened. Add a slot
  (`#3` or `#@3`), a full number (`#@23`), or `free` (`#@free`, `<chrome @free`, `^github @free`).
  Ctrl+K then `@` also lists destinations on compatible results. Shift+Enter stays here for moves and launches.
- **Numbered results**. Hold Ctrl to replace the first ten result icons with 1–9 and 0.
  Ctrl+digit uses Enter on that row, Ctrl+Shift+digit uses Shift+Enter. Headers, tips and section links
  take no numbers. Confirmation still applies. Help and private view are excluded. In Settings, turn off
  **Numbered results** to get workspace shortcuts back. Ctrl+K always numbers its own rows.
- **Open on a free workspace**. Type `chrome @free` or `@free chrome` in All or Apps. Just `@free`
  lists applications. Alternatively, select an **Application** result, press **Ctrl+K**, and type `free`. F1 searches
  like `empty workspace` prepare the Apps search. The chip or menu shows the destination before launch.
  **Enter** follows the launch and **Shift+Enter** stays here. For a running app this requests a new window.
  Ordinary Enter, Ctrl+Enter and numeric targets keep their existing behavior.
  The launcher starts after the displayed slot on the invoking monitor and wraps through 9, 0, 1. It skips
  displayed workspaces, managed windows (including minimized ones) and launches pending for up to 15 seconds.
  A full monitor or offline GlazeWM disables the action. A changed destination requires a fresh choice.
- **Send to a workspace:** add `@N` to the query, or use **Ctrl+1…9** with Numbered results off. One digit means slot N in the group of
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
    names its page guessed from History (`browserTabs.inferUrls`); without a guess it has no URL, so no alias. With the
    browser extension connected, its tab rows with an http(s) address answer the alias too (same page ignoring the scheme,
    `www.`, the fragment and a trailing slash; each tab or profile a row of its own), and "Page · not open" shows only when
    no row can show the page (2026-12-12).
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

## Is it running?

- **Tray icon = running.** While GlazeLauncher runs, its icon (the steel tile with a lens) is in the notification area
  (on Windows 11 perhaps in the overflow, ^). No icon: it isn't running. A crashed launcher's icon can stay until the
  pointer passes over it.
- **It comes back on its own.** GlazeSupervisor (GlazeWM starts it at sign-in) starts the launcher again at once after a
  crash and about 11 s into a hang. The new launcher then shows one notification, "GlazeLauncher restarted" ("… stopped
  unexpectedly" or "… stopped responding", "and was started again"). A Quit, an update's `--quit` or signing out shows
  none. After 10 crashes in 10 minutes the supervisor stops trying and says so in a message box. How often it crashes:
  on the work PC, not once from 2026-12-09 to 2026-12-16 (35 starts in `launcher.log`, all deploys, sign-ins or GlazeWM
  restarts; no unhandled errors, nothing in Windows Error Reporting).
- **Starting it by hand:** Start menu or Windows Search, **GlazeLauncher** (setup makes the shortcut). It opens the
  launcher, starting it under the supervisor first when it isn't running (`GlazeSupervisor.exe --open`). Or restart
  GlazeWM: exit it (Alt+Shift+E) and start it again, or sign out and in, because GlazeWM's `startup_commands` start the
  supervisor. Reloading the config (Alt+Shift+R, `wm-reload-config`) doesn't run startup commands, so it doesn't start
  the launcher. With GlazeWM's Alt+Space binding (`GlazeSupervisor.exe --ensure`) Alt+Space starts it too; the
  launcher's own hotkey can't, since it lives in the launcher.
- **Logs** in `%LOCALAPPDATA%\GlazeLauncher\`: `launcher.log` (each start is `INFO starting (pid N, supervised)`, a crash
  an `ERROR unhandled …` line before it, a restart notice `restarted by the supervisor; telling the user`) and
  `supervisor.log` (`launcher ended with code 0x…; restarting in N s`, then `launcher started (pid N) after a crash`).
  `installer\diagnostics\Smoke-Check.ps1` checks the launcher, the supervisor and the shortcut.

## Result actions

Every result has a list of actions. **Enter** runs the first (the default). **Ctrl+K**, or **→** with the caret at the end
of the query (except on folders, which → opens for browsing), opens the list for the selected result in place of the results; the search box shows the result as a chip
(`[icon] Claude › Move to workspace`) and filters the list as you type. Enter runs the selected action, → or Enter opens a
submenu (`›`), ← (empty filter) or Esc goes back a level, and Esc on the results closes the launcher. The footer under
the results is built from the selected result's actions: the default, Ctrl+K, and every action with a shortcut (for a
submenu without a summary hint, such as Open shell ›, its rows' shortcuts).

- **The filter keeps word starts** (`navigation.wordStartActionFilter`, on; `ActionFilter.cs`): only matches at the start
  of an action's words, and initials, count (`end` → End task, not Close window; `raa` → Run as administrator). When
  nothing matches that way, the looser matches (substrings, letters in order) show instead, so nothing becomes
  unreachable. Off: any match counts, as before.
- **The filter also searches one level of submenus.** A submenu row shows as `Open shell here › Terminal as administrator`
  (or just its own title when that already starts with the submenu's, as in `Move to workspace 13`), and must match at
  least as a substring. So `admin` lists the three elevated shells, and `13` on a window lists "Move to workspace 13".
- **Ctrl+1…9 and Ctrl+0 run the first ten rows** of the list as shown (filtered or not), numbered on the left; with Shift
  they run the row's Shift variant. A submenu row opens, and End task is only armed (↵ confirms). Inside the list this
  replaces the result-list shortcuts on digits, so Ctrl+N labels aren't shown on rows; in a workspace submenu row N is still
  workspace N. On the result list Ctrl+1…9 picks results by default.
- **The other shortcuts shown on rows work inside the list too**, whichever row is highlighted: Ctrl+↵ runs the level's
  Ctrl+↵ action (Bring to this workspace on a window, not the highlighted Switch to window), Ctrl+Shift+↵ its own action or
  Ctrl+↵'s Shift variant, Ctrl+W closes (`ResultAction.ForEnterInList`, `TryShortcut`). A chord no action has, plain ↵ and
  Shift+↵ run the highlighted row; a click runs the clicked row even with Ctrl held. Actions that need confirming never
  run from a chord; on the result list a chord of one (Ctrl+Delete on a process) only arms it, and the second ↵ runs that
  action, not the row's default (`ResultConfirmation.ArmedActionId`).

| Result | Actions (shortcut) |
|---|---|
| App | Switch to its window / Switch to its next window, or Open (↵) · Open new window (Ctrl+↵, when open) · Open on workspace › (`@`, +Shift stay) · Bring to this workspace (when a window is elsewhere) · Move to workspace › (when open) · Run as administrator (Ctrl+Shift+↵; programs and desktop Store apps, a muted row for UWP apps) · Open file location (Win32 apps only) · Open [new window] on a free workspace (`@free`, +Shift stay) |
| Window | Switch to window (↵) · Bring to this workspace (Ctrl+↵, when elsewhere) · Move to workspace › (`@`, +Shift stay) · Open file location · Open another as administrator · Restart as administrator (↵ twice) · while GlazeWM runs, as the `#` list has them: Move to monitor › (2+ monitors), Toggle floating, Toggle fullscreen, Minimize, Keep on top / Stop keeping on top · Copy title (Ctrl+C) · Copy exe path · Close window (Ctrl+W) · End task |
| With `@N` in the query | App: Open on workspace N (↵, Shift+↵ stay); window: Move to workspace N (↵, Shift+↵ stay); browser or Explorer tab: Move window to workspace N (↵, selects the tab there; Shift+↵ stay); file, `.exe`, shortcut, known or indexed folder, typed path, environment variable with a path, favorite (a new browser window) and Windows Settings page: Open on workspace N (↵ switches there first; Shift+↵ opens it here and sends its new window there). Commands, keys, the calculator, the clipboard, web search and plugin items don't take `@N`; with nothing else matching, the footer says which kinds do |
| The window in front (`#`, the home row) | Move to workspace › (`#@`, +Shift stay) · Explorer only: its selection (Copy selected path / Copy N selected paths, one per line; one file: Open with ›, Run as administrator Ctrl+Shift+↵ for programs; Open selected in VS Code) and its folder (Open shell here › with Terminal Ctrl+↵, Copy folder path, Duplicate this folder, Open folder in VS Code) · Move to monitor › (with 2+ monitors: the workspace shown there; Shift+↵ stay) · Toggle floating · Toggle fullscreen · Minimize · Keep on top / Stop keeping on top · Copy title · Copy exe path · Open file location · Open another / Restart as administrator · Close window (Ctrl+W) · End task. A window GlazeWM doesn't manage (or GlazeWM not running) gets only Copy title, Copy exe path, Open file location, the administrator rows, Close (`WM_CLOSE`) and End task |
| Known folder (Downloads, Documents…) | Open (↵, in File Explorer; with `folders.openIn = tab` Shift+↵ Open in new window) · for a real path: Open folder with › · Open shell here › (Terminal Ctrl+↵, as administrator Ctrl+Shift+↵; not on a network share) · Open file location · Copy path · aliases |
| Command | Run (↵) |
| Windows action | Its action (↵; ↵ twice for Shut down, Restart, Sign out, Sleep, Hibernate, Empty Recycle Bin) · aliases |
| Indexed folder | Open (↵; with `folders.openIn = tab` in an Explorer tab, and Shift+↵ Open in new window) · Open folder with › (your apps for folders, then the installed VS Code, Rider and Visual Studio) · Open shell here › (Terminal Ctrl+↵, Terminal as administrator Ctrl+Shift+↵, PowerShell 7, Command Prompt, each also as administrator) · Open file location · Copy path · Exclude from the index (↵ twice; GlazeIndex `exclude`: search skips it, its size still counts) or, on a folder shown as excluded while browsing, Include in the index again |
| Indexed file | Open (↵), or Open with *your Enter app* (↵) then Open with default app · Open file location (Ctrl+↵) · Open with › (see below) · Run as administrator (Ctrl+Shift+↵; `.exe`, `.bat`, `.cmd`, `.com`, `.msi`) · Open shell in its folder › (the same six rows) · Copy path (Ctrl+C) · Copy name |
| Environment variable (`%`) | A folder: Open · Open folder with › · Copy value · Copy `%NAME%` · Open shell here › · Open file location. A file: as an indexed file, then Copy `%NAME%`. Other values: Copy value (↵) · Copy `%NAME%`. All: Edit environment variables · aliases (an extended kind, with `aliasesEverywhere`) |
| Command (`>`) | Run (↵) · for a GlazeWM command, Copy command; its subtitle names the key GlazeWM's config binds to it (`GlazeWM · focused window · Alt+F`), once the Keys scope has read the config |
| A home screen row in Recent or Recently opened | Also: Remove from Recent (Ctrl+Delete; the launcher stays open and the home screen redraws). Recent: its score goes, so it leaves Recent until you use it again (what was learned for typed text, and pins, stay). A file or folder also goes on `home.hiddenRecent`, which keeps it out of Recently opened; Windows' own Recent items aren't touched. Settings › Home screen › Show them again clears that list |
| An app, file, folder, favorite, shortcut, command, Settings page or environment variable | Also: Pin to Home (Ctrl+K; up to 20): a "Pinned" section on top of the home screen, in pin order, above Recent; Unpin from Home takes it off. A pin whose result isn't there now (a file gone) shows as "not available now" with Unpin. Pins live in `home.pinned` in settings.json, so Reset learned ordering leaves them. Not the same as Ranking › Pin first for 'text' (first for one typed text) or a clipboard entry's Keep |
| Every result that can have aliases (see Aliases) | Also, last: Add alias… (text entry) · Aliases › (when it has any; Enter on one removes it). Added by `SearchEngine.ActionsFor` from the result's `AliasKey` |
| Browser tab | Switch to tab (↵) · Bring window to this workspace (when elsewhere) · Move window to workspace › · Copy URL (when the URL is known; "Copy URL (guessed from History)" for a background tab) |
| Explorer tab | Switch to tab (↵) · Bring window to this workspace (when elsewhere) · Move window to workspace › · Open folder with › and Open shell here › (the six shells, Terminal Ctrl+↵, as administrator Ctrl+Shift+↵; folders on this PC) · Copy path |
| Browser favorite | Open (↵: the tab where it's open, else a new tab; Shift+↵ Open in new window) · Open in new tab (Ctrl+↵, even when open) · Open in new window · Copy URL |
| Shortcut (shortcut folders) | Folder target: Open (↵, `folders.openIn`, Shift+↵ new window in `tab` mode) · Open folder with › and Open shell here › (local only, Ctrl+↵) · Open file location · Copy path · Open shortcut location. File or app target: Open (↵, the `.lnk`) · for a local target the indexed file's other actions on the target (Open file location Ctrl+↵, Open with ›, Run as administrator Ctrl+Shift+↵ for programs, Open shell in its folder ›, Copy path); for a network target Open file location (Ctrl+↵) and Copy path · Open shortcut location. Web link: Open (↵) · Copy URL · Open file location (Ctrl+↵, the `.url`). Plain file: as an indexed file. All: aliases |
| Go to workspace | Switch to the workspace (↵) |
| Key (the `!` cheat sheet) | GlazeWM binding: Run (↵, its commands as written) · Copy keys · Copy command. Launcher key: nothing to run · Copy keys |
| Clipboard entry (`"`) | Paste (↵, into the window that was in front) · Copy only (Shift+↵) · for a Rich entry: Paste as plain text (Ctrl+Shift+↵; Shift: Copy as plain text) and Copy as plain text, swapped with Paste / Copy (as "Paste with formatting" / "Copy with formatting") by `clipboard.pastePlainByDefault` · Keep (never removed by the limits) / Stop keeping · Delete entry (Ctrl+Delete, the launcher stays open) · Clear clipboard history: last hour / last day / all (↵ twice; kept entries stay) |
| Recent search (`;`) | Search again (↵: its scope and text back in the box) · Open *result* again (Ctrl+↵, when it opened one: searches again and runs the same result once it shows, within 3 s) · Copy search text · Remove from recent searches (Ctrl+Delete, the launcher stays open) · Clear recent searches (↵ twice). Nothing is recorded in the usage store |
| Process (`&`) | With a window: Switch to window (↵) · Bring to this workspace (Ctrl+↵, when elsewhere) · Move to workspace › (`@`); without one ↵ opens this list · Show its windows › (2+ windows) · Open file location · Copy exe path (Ctrl+C) · Copy PID / Copy PIDs · Open another / Restart as administrator (as on a window) · a program row: Instances › (each process, busiest first: End PID N, ↵ twice) · End process / End all N instances (Ctrl+Delete arms, ↵ runs; ↵ twice in this list) · End process tree (children first; only when it has child processes) · explorer.exe: Restart Windows Explorer (Ctrl+Delete, ↵ twice) instead · protected: a muted "Can't end it here" row with the reason |
| Plugin item | The plugin's actions for its type (its default on ↵; shortcuts it declares: Ctrl+↵, Shift+↵, Ctrl+Shift+↵, Ctrl+Delete, Ctrl+Backspace, Ctrl+letter except K J N P), then the built-ins of the type's base it offers: `path` as an indexed file or folder (Open, Open file location, Open with ›, Run as administrator, Open shell ›, Copy path), `url` (Open, Copy URL), `window` (as a window result), `text` (Paste, Copy only) · aliases. A plugin shortcut wins over a built-in's on the same keys |

- **Chords every kind shares** (`Chords`, added by `SearchEngine.ActionsFor` where the result doesn't use the chord
  already): **Ctrl+C** runs the first copy row (Copy path, Copy URL, Copy value, Copy result…) when no text is selected
  in the search box (with a selection it copies that text, as before); **Ctrl+Shift+E** runs Open file location;
  **Ctrl+Shift+C** opens the first shell of Open shell › (Terminal); **Ctrl+Shift+V** pastes a clipboard entry as plain
  text. These are an action's `AlsoShortcut`: the action list shows them next to its own shortcut, the footer doesn't.
- **Consistent shortcuts** (`actions.consistent`, off by default, Settings › Keys; `ActionContract.cs`, applied last by
  `SearchEngine.ActionsFor`): **Ctrl+↵** always opens another one: an app's new window, a favorite's new tab, a folder or
  Explorer tab in a new Explorer window; on a window result it stays Bring to this workspace ("another" of a window
  doesn't exist); where there's nothing to open again (a file, the calculator) it does what ↵ does. **Ctrl+Shift+↵** is only
  ever "as administrator" (a rich clipboard entry's plain paste stays on Ctrl+Shift+V). The file location is Ctrl+Shift+E
  and a shell Ctrl+Shift+C only (they lose Ctrl+↵), and Shift+↵ on a shell row no longer runs its administrator twin. The
  Ctrl+K list has one order after the default: other ways to open, workspace and monitor, window state, administrator,
  location and shell, copy, aliases and ranking, then close and destructive rows; Ctrl+1–0 then hit the same kind of row on
  similar results. A plugin's own actions keep the chords it declared. The Keys list's Ctrl+↵ line follows the switch.
- **Explorer tabs** also have **Open in new window** (another Explorer window on the tab's folder).
- **The footer counts what has no key:** its Ctrl+K part reads `Ctrl+K +4 actions` when that many of the result's other
  actions have no key shown in the footer (Move to monitor ›, Pin to Home…), else `Ctrl+K actions`
  (`Scopes.ActionsHint`). In the action list one hint says how to go back: `Esc ← back` with an empty box, `Esc back`
  while it has text (← moves the caret then).
- **Shortcuts work without opening the list:** a Ctrl chord is looked up in the selected result's actions and their
  submenus. With Numbered results off, Ctrl+3 runs "Move to workspace 13". Shift added to a shortcut runs the action's "stay here" variant.
  A Ctrl+Enter or Shift+Enter that matches nothing falls back to the default (as before).
- **Open on workspace N for anything that opens a window** (`SearchEngine.ActionsFor` with `ResultItem.LaunchTarget`,
  `ActionKits.OpenOnWorkspace`/`OpenTarget`, `Actions.OpenOn`, `Associations.cs`): a result that opens a path or address
  gets Open on workspace N first. Enter switches to workspace N, then opens it. Shift+Enter opens it here and sends its
  new window to N: the next window GlazeWM manages from the program that opens it (Explorer for folders, the default
  browser for addresses, the program Windows associates with the file's extension; within 15 s). A favorite or a folder in
  Explorer-tab mode opens a new window, since its Enter may reuse a window on another workspace. A file that opens in a
  program already running may reuse that window, which then stays where it is; with Shift a later window of that program
  could be the one moved, and for a program Windows doesn't name (a Settings page) the next new window is.
- **Move / Open on workspace ›** lists the slots on all connected monitors, including empty workspaces. The monitor
  you're on comes first, in slot order 1–9 and then 0. Rows show what is on each workspace (`chrome, Signal`, `empty`,
  `current`) and can be filtered by workspace label. Enter follows the window, and Shift+Enter stays on this workspace.
  With Numbered results off, Ctrl+digits use the current monitor for Open on workspace for apps, Move to workspace for windows.
- On an **App** result with several open windows, **Move to workspace** moves the window Enter would focus.
  **Bring to this workspace** uses that window if it is elsewhere, or the first open window elsewhere in the snapshot.
  The two action rows show the chosen window's title. To move a particular window, select its **Window** result.
- On a **browser or Explorer tab**, **Bring window to this workspace** and **Move window to workspace ›** move the
  entire containing window, follow it, and select the tab from the result. The picker includes all connected monitors;
  Use `@N` from the results as on a window. Shift moves the window without following.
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
  supervisor ends a UI that is unresponsive for about 11 s. Frecency is recorded like a normal launch, once it started; a
  declined UAC prompt (error 1223) isn't counted. A cancelled UAC prompt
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
  Store apps) and indexed `.exe` files (`<text> *.exe`, 40 hits fetched in the background; the rows rebuild when they
  arrive), up to 8 rows. Indexed copies of one program are one row by file name (`OpenWith.GroupCopies`): the copy in
  Program Files, `%LOCALAPPDATA%\Programs` or straight in Windows / System32 is on the row (`ExeRank`), the detail says
  `· 7 more copies`, and **Another copy ›** lists the rest; copies of an app's own program go under the app's row. Enter on a candidate opens **Open once** · **Always offer for .md** · **Always offer, and use for Enter on .md**;
  the last two save a rule and open the file. A rule that is the Enter action makes the file's first two actions
  "Open with X" (↵) and "Open with default app". The first Enter rule for the extension wins, then one for `*`; a new Enter
  rule goes to the top of the list. On a `.sln` or `.slnx` (`openWithSolutionIdes`, on), every installed Visual Studio,
  Rider and VS Code (Start menu apps whose program is `devenv`, `rider64` / `rider`, `Code`) follows the user's apps,
  detail "installed IDE"; Visual Studio and Rider open the solution, VS Code its folder. Windows' handlers are enumerated
  on the UI thread and cached for a minute per extension. The submenu carries `ActionFlags.NoShortcuts`, so the footer and Ctrl-chord lookup never build it (only
  opening it, or filtering Ctrl+K, does).
- **Text-entry levels and keep-open actions** are general: a `ResultAction` with `Input` builds its rows from the typed text,
  `ActionFlags.KeepOpen` runs an action without hiding the launcher (then searches `ThenQuery`, or rebuilds the list), and
  `ActionFlags.Disabled` marks an informational row.
- **Action IDs** (`ResultAction.Id`): each built-in action has a stable ID such as `window.close`, `app.newWindow` or
  `path.copy`, independent of its wording. Code that looks for an action (the plugin protocol's built-in IDs, the `#`
  list's shared rows, the footer) uses the ID, so titles can change freely. Icons come from `Glyphs` (one per verb), and
  second-Enter texts from `ConfirmText` ("Press ↵ again to …").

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
  "openWithSolutionIdes": true,
  "workspaceOrder": "primaryFirst",
  "windowWidth": 720,
  "home": { "recent": 6, "recentlyOpened": 4, "openWindows": 40, "favorites": false, "keysTip": true },
  "search": {
    "openWindowsFirst": true,
    "learnFromPicks": true,
    "rankingDiagnostics": false,
    "demoteBuildFolders": true,
    "featureSuggestions": false,
    "buildFolders": ["node_modules", "bin", "obj", ".git", ".vs", "packages", "dist", "build", "target", "__pycache__",
      ".venv", ".gradle", ".idea"],
    "rankAdjustments": [{ "key": "app:<the app's id>", "title": "Outlook", "kind": "App", "steps": -1 }],
    "providers": { "apps": true, "windows": true, "tabs": true, "explorerTabs": true, "favorites": true, "shortcuts": true,
      "folders": true, "files": true, "commands": true, "keys": true, "windowsActions": true, "clipboard": true,
      "settingsPages": true, "calculator": true, "paths": true, "env": true, "webSearch": true },
    "sectionSizes": { "windows": 5, "apps": 4, "shortcuts": 4, "tabs": 3, "explorerTabs": 3, "favorites": 3, "commands": 3,
      "settings": 3, "files": 5, "keys": 0, "clipboard": 0, "calculator": 1, "paths": 6, "env": 0 },
    "sectionOrder": ["paths", "windows", "apps", "shortcuts", "tabs", "favorites", "explorerTabs", "commands", "settings",
      "files", "env", "keys", "clipboard"],
    "webSearchUrl": "https://www.bing.com/search?q={query}"
  },
  "folders": { "openIn": "window" },
  "browserTabs": { "matchUrls": true, "siteIcons": true, "inferUrls": true },
  "favorites": { "folders": ["Launcher favorites"], "detectOpen": true },
  "navigation": { "emacsKeys": true, "wordStartActionFilter": true },
  "actions": { "consistent": false },
  "shell": { "default": "" },
  "accessibility": { "announceResults": true, "reduceMotion": false },
  "fileIndex": { "autoStart": true, "exePath": null },
  "clipboard": { "keepAfterRestart": true, "maxSizeMB": 1024, "keepEntries": 0, "keepDays": 0, "images": true, "files": true,
    "richText": true, "pastePlainByDefault": false, "excludedApps": ["KeePass", "KeePassXC", "1Password", "Bitwarden"] },
  "focusBorder": { "enabled": true, "color": "", "width": 3, "cornerRadius": 8 },
  "presentMode": { "position": "bottom", "size": "medium", "display": "focus", "displayName": "", "idleSeconds": 3,
    "keepUntilNextKey": false, "maxLines": 4, "windowsShortcuts": true, "clickRipple": true, "outcome": true,
    "alignment": "center", "teaching": false, "strictDisplay": false, "privateView": false, "barActions": false, "pauseKey": "" },
  "windowActions": { "runAsAdmin": true, "restartTimeoutSeconds": 60 },
  "frontWindow": { "enabled": true, "homeRow": false },
  "preview": { "enabled": true, "width": 360, "position": "auto", "clipboard": true, "tabCaptures": true },
  "plugins": { "vscode": { "enabled": true, "searches": { "tabs": { "sectionSize": 3, "prefix": "{" } } } }
}
```

Every key at its default, except the examples in `aliases`, `indexedFolders`, `openWith` and `plugins` (all empty by
default) and `search.sectionOrder`, which is absent by default and shown here with the built-in order. The keys are
described below.

- `presentMode` (`PresentMode.cs`): present mode's overlay (see Using it). There is no on/off here on purpose: present
  mode always starts off, so its keyboard hook never comes back by itself after a restart. `display`: `focus` (the
  default), `primary`, or a monitor's device path (`\\?\DISPLAY#…`, from `QueryDisplayConfig`); `displayName` is its label
  when it was picked, for the settings page while it's missing. `position`: `bottom` (the default) or `top`. `size`:
  `small`, `medium` (the default) or `large`. `idleSeconds`: 1–60 (default 3). `keepUntilNextKey`: `false` by default; `true`
  never fades key lines (a lone "Present mode on" still fades). `maxLines`: 1–8 (default 4). `windowsShortcuts`, `clickRipple` and `outcome`: on by default. Unknown values fall back to the defaults;
  numbers are clamped. `alignment` is `left`, `center` (default) or `right`. `teaching`, `privateView`, `strictDisplay`
  and `barActions` default to false. `pauseKey` is empty by default. Ctrl+Shift+F9, F10 or F11 can be reserved
  for a running session. Unrelated preference changes preserve existing cards.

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
  shown on the General page under the hotkey).
- `cheatSheetHotkey` (default `""`, none: nothing changes until set): opens the launcher in the Keys scope (`!`), or
  closes it when it already shows the keys (see "Keyboard shortcuts" in Using it). Same form and rules as `hotkey`, and
  it can't be the launcher hotkey. Trimmed on load; `null` means `""`. Registered, retried and re-applied on hand edits
  like `hotkey`; an unusable value registers nothing (logged, and shown on the Keys page).
- `navigation.emacsKeys` (default `true`): Ctrl+J / Ctrl+N move the selection down and Ctrl+P / Ctrl+U up (see Using it).
  `navigation.numberedResults` (default `true`) assigns Ctrl+digits to numbered results. Disable for workspace shortcuts.
  `navigation.wordStartActionFilter` (default `true`): the Ctrl+K filter keeps word starts first (see Result actions).
- `actions.consistent` (default `false`): one meaning per chord on every kind of result and one Ctrl+K order (see Result
  actions, "Consistent shortcuts"). Off: each kind keeps its own Ctrl+↵ and order, as before.
- `home.keysTip` (default `true`): the first-run tip on top of the home screen; turned off once F1 or Ctrl+K is used.
- `home.recentSearches` (default `0`, 0–20): a "Recent searches" section on the home screen (after Recently opened, its
  header says `; for all`), newest first. 0: they show only after `;`.
- `home.pinned` (default `[]`): results pinned to the home screen, in order, each `{ "key": "<usage key>", "title": "…" }`
  (the title shows while the result isn't there); up to 20, a repeated key dropped.
- `home.hints` (default on), `home.seenHints` (used hint IDs) and `home.hintDays` (last use by day number).
  The hint history records no search text. Show the hints again clears both collections.
- `home.hiddenRecent` (default `[]`): paths taken off the home screen with Remove from Recent; Recently opened leaves them
  out (up to 500, oldest dropped first). Settings › Home screen › Show them again empties it.
- `search.providers.webSearch` (default `true`) and `search.webSearchUrl` (default Bing): web search after `??`. An
  address that isn't http or https or lacks `{query}` is kept as written but searches with the default (the settings
  window refuses it). Empty means the default.
- `openWithSolutionIdes` (default `true`): Open with › on `.sln` and `.slnx` lists the installed IDEs.
- `accessibility.announceResults` (default `true`): a screen reader hears the selected row and a new list's count (see
  Using it); nothing changes on screen. `accessibility.reduceMotion` (default `false`): no open slide and no selection
  spring, and present mode's overlay without motion, even while Windows' "Show animations" is on (off: they follow
  Windows). Both apply at once.
- `windowActions.runAsAdmin` (default `true`): Ctrl+K on a window offers Open another as administrator and Restart as
  administrator, and an elevated window's subtitle says `administrator` (see Result actions). `false`: window results
  are exactly as before. `windowActions.restartTimeoutSeconds` (5–600, default 60): how long Restart waits for the app
  to close before giving up without relaunching it. Both are read when a window's actions are built.
  `windowActions.recentWindows` (default `false`): Recent windows (Using it); off forgets the list at once.
  `windowActions.recentItems` (default `false`): Recent windows also keep the exact tab or document (Using it).
- `processes.groupByExe` (default `true`): the Processes list (`&`) has one row per program; `false`, one per process.
  `processes.showAllUsers` (default `false`): also other users' and the system's processes (they can't be ended without
  administrator rights). `processes.refreshSeconds` (0–30, default 2): seconds between samples while the list is shown;
  0 samples once per launcher open. All three are read on each search.
- `reviewLinks` (default `[]`): `{ "url": "https://github.com/owner/repo/pull/", "folder": "C:\\src\\repo" }` objects,
  at most 50; an address must be http(s) without a user name, a folder a full path (Using it › Review links).
- `projects.enabled` (default `false`): Save project… and the saved projects (Using it › Projects); the projects
  themselves are in `projects.json`, not here.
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
  commands (with their `★` badge); off leaves them out of Recent as before. Settings › Home screen, "Favorites in Recent".
  Browser tabs never show in Recent (their usage is counted per browser, and a tab is gone once closed).
- `search.openWindowsFirst`: within one match tier, open windows (other workspaces, then this one) rank above apps and
  commands. Off: the tier, then the score (match, provider priority, frecency) decide alone; on the home screen and in
  empty scope lists open windows then go by workspace and title, without putting other workspaces first.
- `search.learnFromPicks` (default `true`): the learned order (Using it › The order learns from what you pick): what was
  picked for the typed text lifts it inside its tier, a pick made 3 times for the same text comes first for it, and a pick
  below the first row counts 1.5. On by default because it only reorders matches that are about equally good (at most 30
  points inside one tier) or after three identical picks, says why on every row, and can be undone (Forget, Reset). Off:
  the older boost (`min(4·use, 12) + min(8·workspace use, 24)`) and pins still apply. New diagnostics stop.
- `search.rankingDiagnostics` defaults to false and requires learning. It saves timing, length, hashed item IDs,
  rank and transitions locally. Schema v2 adds nullable integer fields for the alternative rank (zero means
  outside the displayed list) and eight displaced-result counts. Older rows keep nulls. New diagnostic rows omit the typed text. Maintenance limits the log to 90 days
  and 50,000 rows. Learned query pairs have separate retention and can contain up to 12 readable characters.
- `search.demoteBuildFolders` (default `true`) and `search.buildFolders` (folder names, any case; a missing list is the
  default above, `[]` demotes nothing): file index results inside one of those folders rank after everything else that
  matches (Using it, the order paragraph). Off: exactly the order before 2026-12-12. GlazeIndex's own `demoted` names
  (File index page) only order files among themselves and are a separate list.
- `search.combineDuplicates` (default `false`): Combine duplicates in All (Using it). Off: All is exactly as before.
- `search.rankAdjustments` (default `[]`): results ranked lower or higher (Using it, "Rank a result lower or higher"). Each
  has `key` (an item key, `win:<process>` for an app's windows, a hashed `site:` key for a site's tabs), `title` and `kind`
  (shown in Settings) and `steps`, −8 … +8 without 0 (±8: always last / first). Loading drops empty keys, zero steps and
  repeated keys and clamps the steps; at most 500. Empty: the order is exactly as before.
- `search.featureSuggestions` (default `false`): "How to…" in All (Using it). Off: All is exactly as before (including
  "Try *…"); Help (F1) reads everyday questions either way.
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
  `%` is then plain text, so `%appdata%\Code` in All is a typed path). `recentSearches` recent searches (default on;
  behind `;`, plus "Clear recent searches" under `>`; off stops recording and hides the chip, and keeps the history until
  it's cleared). `processes` running processes (default on; behind
  `&`; off hides the Processes chip, stops sampling and forgets the list).
  A later provider gets its switch the same way: a property, a key and one `ProviderSwitches.ByKey` row, the switch in
  its section's row of `Sections.All` (`Sections.cs`), and one row on the Search & ranking page (its title and description; the
  prefix and the rows field come from the table).
- `search.sectionSizes`: rows per section in the All scope (0–20). 0 keeps that kind out of All entirely, the top hit and
  the home screen included; it shows only through its prefix or chip. `files` is the "Files and folders" section, shared by
  the known folders and GlazeIndex; the index is asked for 12 results, or one more than a larger section. `explorerTabs`
  is the "Explorer tabs" section (its own, so the browser tabs' section and size are unchanged); `favorites` the
  "Favorites" section, between them; `shortcuts` the "Shortcuts" section, right after Apps (4); `settings` the "Settings"
  section (Windows Settings pages and classic tools), after Commands (3); `keys` the "Keys" section,
  **0 by default** (keyword-only: keys show only after `!`); `clipboard` the "Clipboard" section, last, **0 by default**
  (copied text shows only after `"`); `calculator` the calculator's row pinned on top of All for typed math, **1 by
  default** (it's one row; any size above 0 shows it, the Search & ranking page offers 0–1), 0 = only after `=`; `paths` the "Paths"
  section (typed paths), first, 6; `env` the "Environment variables" section, after Files, **0 by default** (only after `%`);
  `recentSearches` the "Recent searches" section, after Clipboard, **0 by default** (only after `;`); `processes` the "Processes" section, after
  Recent searches, **0 by default** (only after `&`).
- `search.recentSearchesKeep` (default `200`, 1–1000): how many recent searches are kept (the newest).
- `search.sectionOrder` (absent by default = the built-in order, plugin searches after it): the order of the sections in
  All, as keys: `paths`, `windows`, `apps`, `shortcuts`, `tabs`, `favorites`, `explorerTabs`, `commands`, `settings`, `files`,
  `env`, `keys`, `clipboard`, `recentSearches`, `processes`, and `plugin:<plugin id>:<search id>` for a plugin search (`SectionOrder` in `Settings.cs`). Only the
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
  means every file; `folder` (stored `<folder>`) means folders, for Open folder with › (`{path}` is the folder). Rules without `exe` are dropped on load.
- `workspaceOrder`: `"primaryFirst"` (the default: group 1, `11`–`19`, is the Windows primary monitor, the others follow
  left to right) or `"leftToRight"` (every monitor by position, the primary too), for a GlazeWM config that binds
  `11`–`19` to the leftmost monitor. A change re-syncs the workspaces at once. See Workspace manager. Settings › General ›
  Workspaces, "Number the monitors left to right".
- `shell.default` (default `""`): the shell Open shell › lists first, which Ctrl+↵ on a folder and Ctrl+Shift+C open:
  `terminal`, `powershell` (7 when on PATH) or `cmd`; empty means Terminal when installed, else PowerShell (as before).
  Settings › Files & folders › Shell listed first.
- `search.fileMinLetters` (default `3`, 1–6): file search asks GlazeIndex from this many letters on. Settings › Files &
  folders › File search.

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
field has focus (in the search box, Esc first clears the search). GlazeWM tiles it like any window. Every change is saved
at once; "Edit settings.json ›" at the bottom left (Tab to it, then Enter) opens the file. For screen readers,
`AccessibleNames.Apply` names every field and check box from the text beside or above it (a check box by its first
sentence, the rest as help text; rows built in code by their first line), status lines (`…Status`, `…Message`, `…Usage`)
are polite live regions, page titles and section labels are headings, and list rows read their title; a control with its
own `AutomationProperties.Name` keeps it. A change to `settings.json` from elsewhere (a hand edit, Ctrl+K › Add alias)
reloads the pages unless a field is being typed in.

**Pages** (split into smaller ones on 2026-12-09, the user's request; Workspaces comes later, see the backlog). The page
list is `SettingsPageList.All` (`SettingsIndex.cs`): each page's key, title, glyph, XAML panel and status line. Each page
has its own status line; `SaveToggle` and the number fields write to the line of the page the control is on
(`PageStatusFor`). A page opens by its key, its title or another name (`SettingsPageList.Resolve`, ignoring case, spaces
and punctuation): the pipe's `settings:<page>` and the `>` command **Aliases** use it, and every key the window had before
still opens a page (`general`, `search`, `clipboard`, `present`, `openwith`, `aliases`, `index`, and `plugins`, which was
the Search page scrolled to its plugins and is now a page). Anything else after `settings:` is typed into the search box.
Without a page (Ctrl+, or the "Launcher settings" command) the window opens on General with the search box focused.

- **General:** the launcher hotkey: the current one, Change… (or Enter on the field) waits for "the new keys" (the current
  hotkey is released meanwhile, so pressing it again reaches the field; Esc or leaving the field cancels; a refused
  combination says why and keeps waiting), Reset to Alt+Space, and a status line (what opens the launcher, or that another
  program holds the keys and the old hotkey stays). Open through GlazeWM: the binding-mode name (`glazeSignalMode`; saved
  on leaving the field or Enter, trimmed; empty turns it off).
- **Home screen:** Rows: the four row counts (`home.recent`, `home.recentlyOpened`, `home.openWindows`,
  `home.recentSearches`) and "Favorites in
  Recent" (`home.favorites`); Keys tip: "Show the tip on top of the home screen" (`home.keysTip`).
- **Appearance:** Launcher window: the width (`windowWidth`). Focus border: "Draw a border around the focused window"
  (`focusBorder.enabled`), its thickness and corner radius, and its colour: a field with a swatch showing the colour in use
  (`#rrggbb` or `#rrggbbaa`; saved on leaving the field or Enter; empty, or leaving GlazeWM's colour as shown, keeps
  following GlazeWM) and "Use GlazeWM's colour".
- **Keys:** the keyboard shortcuts hotkey (`cheatSheetHotkey`): the same field and key capture as the launcher hotkey,
  "None" when unset, Change… and Clear, with its own status line. Keyboard: "Switch the keyboard to English while the
  launcher is open" (`switchToEnglish`), "Ctrl+J and Ctrl+N move the selection down, Ctrl+P and Ctrl+U up" (`navigation.emacsKeys`)
  and "Filter the Ctrl+K list by the start of each word" (`navigation.wordStartActionFilter`), "Consistent shortcuts on
  every result" (`actions.consistent`).
- **Search & ranking:** one row per provider (Apps, Open windows, Browser tabs, Browser favorites, Explorer tabs, Known
  folders, Files and folders, Shortcut folders, Typed paths, Environment variables, Commands, Windows actions, Windows
  Settings, Calculator, Keyboard shortcuts, Web search, Clipboard history, Recent searches) with its switch, its rows in All (Known folders
  and Web search share the Files row, Windows actions the Commands row) and its prefix (`??` for Web search). Order in All (`search.sectionOrder`): every section in its current order (built-in ones, then each plugin search with its
  plugin's name), each with its rows in All, "0 rows: not in All", "off", "plugin off" or "not connected", and its prefix as
  a tag; Move up / Move down (or Alt+↑ / Alt+↓ in the list) save at once, Reset to default clears the setting.
  Recent searches: how many are kept (`search.recentSearchesKeep`), how many there are, and Clear recent searches… (asks first).
  Ranking: "Combine duplicates in All" (`search.combineDuplicates`, off), "Open windows first" (`search.openWindowsFirst`), "Learn from what I pick" (`search.learnFromPicks`), "Rank
  files in dependency and build folders lower" (`search.demoteBuildFolders`) with its folder names (`search.buildFolders`;
  comma-separated, saved on leaving the field or Enter; Default puts the list back), **Ranking adjustments**
  (`search.rankAdjustments`: each adjusted result with its kind and level as a tag; Rank lower, Rank higher, Always last,
  Always first and Remove act on the selected one, Remove all asks for a second click within 4 s), a line on
  F1 questions about learning open the learning controls together when space permits. Ctrl+K › Ranking, **Reset learned ordering** (click again within 4 s, keeps manual pins), **Erase ranking history** and a count of what was learned. Help in All: "Suggest Help for questions" (`search.featureSuggestions`,
  off). Web search's address (`search.webSearchUrl`; saved on leaving
  the field or Enter, an unusable address refused with the reason; Default puts Bing back).
- **Windows & preview:** The window in front: "Act on the window that was in front…" (`frontWindow.enabled`) and "Show it
  as a This window row…" (`frontWindow.homeRow`). Window results: "Recent windows…" (`windowActions.recentWindows`, off),
  "Also remember which tab or document was in front…" (`windowActions.recentItems`, off), Projects: "Projects: Save
  project…" (`projects.enabled`, off),
  the Run as administrator switch
  (`windowActions.runAsAdmin`) and Restart's wait in seconds (`windowActions.restartTimeoutSeconds`). Processes (&): "One
  row per program…" (`processes.groupByExe`), "Also list other users' and the system's processes…"
  (`processes.showAllUsers`, off) and the seconds between updates (`processes.refreshSeconds`). Window preview: "Show
  a live preview of the selected window…" (`preview.enabled`), "Also preview the selected clipboard entry…"
  (`preview.clipboard`), "Wrap long lines in the clipboard preview…" (`preview.wrap`), "Keep screenshots of browser tabs…" (`preview.tabCaptures`), its width (`preview.width`) and where
  it goes: four boxes that act as one choice (`preview.position`).
- **Browser & tabs:** Browser tabs: "Match tabs by URL" (`browserTabs.matchUrls`), "Guess background tabs' URLs from History"
  (`browserTabs.inferUrls`) and "Show site icons" (`browserTabs.siteIcons`, tabs and
  favorites). Favorites: the folder names (`favorites.folders`) as a list with a name box, Add (or Enter) and Remove, and
  "Detect open favorites" (`favorites.detectOpen`). Review links (`reviewLinks`): a box with one `address => folder` per
  line, saved on leaving it; lines it can't use are named and not saved, and a folder that doesn't exist (yet) is named.
- **Files & folders:** Folders: "Open folders in an Explorer tab" (`folders.openIn`, off = `window`). Shortcut folders:
  the folders (`indexedFolders`) as a list with each
  one's badge as a tag, Add folder… (a folder picker; a network folder is refused with the reason) and Remove, and the
  selected folder's badge (saved on Enter or leaving the field; empty = `Shortcut`).
- **Open with:** the rules as a list (name, file types, program, an "↵ Enter" tag), Add app… (a file picker; the name
  comes from the exe's description), Remove, Move up / down, and an editor for the selected rule: name, program (Browse…),
  arguments, file types (`txt, md` or `*`), "Use for Enter on these files". A field saves when it loses focus or on Enter.
- **File index:** GlazeIndex's settings through its pipe (`IndexClient.Settings.cs`: `status`, `settings`,
  `settings.set`, `drive`, `exclude`): drives as check boxes with file system, free space, state and entries (unsupported
  ones greyed with the reason), excluded folders (Add folder… / Remove), demoted names anywhere and at the drive root
  (comma separated, Save names), and "Show hidden and system files in search". Without GlazeIndex it says so and how to
  start it; Refresh retries at once (a fresh client, no back-off). At the top,
  "Start GlazeIndex for this user (no admin) when it isn't running" (`fileIndex.autoStart`), shown even when the index
  is down.
- **Clipboard** (`SettingsWindow.Clipboard.cs`): the history's switch (the same as the Search & ranking page's row), "Keep it after
  the launcher or the PC restarts", images, copied files, the formatting of copied text (`clipboard.richText`), "Paste
  plain text by default" (`clipboard.pastePlainByDefault`); the size limit (a number and an MB / GB button, saved on leaving the
  field, Enter or switching the unit) with the space in use (`Using 312 MB of 1 GB · 12,345 entries · 210 images · 3
  pinned`, updated as the history changes); entries and days kept (0 = no limit); the programs never recorded (Add /
  Remove, Enter adds); and Clear the last hour / the last day / everything (a second click within 4 s clears; pinned
  entries stay).
- **Plugins** (`SettingsWindow.Plugins.cs`): each plugin that is connected (or was, since the launcher started), has a manifest
  or has settings, with its switch,
  its id and state (`connected · 2 instances`, `running`, `not running`, `off · …`, `not answering`, a declaration error)
  and declaration warnings, and per search its rows in All and its prefix (saved on leaving the field or Enter; the tooltip
  says the plugin's own prefix). Rebuilt when plugins connect or disconnect.
- **Aliases:** "Aliases for every kind of result" (`aliasesEverywhere`), a Filter box (alias, target or kind), every
  alias with what it points to (`→ ChatGPT`, a file's full path; "(not found)" when its provider doesn't know it, "(off: …)"
  for a kind switched off) and its kind as a tag, rename (↵ or Rename; refused when another result has that alias), remove,
  and **Remove not found** for the kinds where not found means gone (files known to be missing, clipboard entries,
  commands and Settings pages; not apps, favorites, shortcuts, keys or plugin items, which may only be unavailable for
  now). The page looks again 2 s after it's shown, once the background file checks are in. The `>` command **Aliases**
  opens this page.
- **Accessibility:** Screen reader: "Read results aloud with a screen reader" (`accessibility.announceResults`).
  Motion: "Reduce motion" (`accessibility.reduceMotion`). A note that F1 or `!` lists every key.
- **Present mode** (`SettingsWindow.Present.cs`) groups the session switch, health, preview, speaker controls,
  presets, teaching, private view, Zebar captions and display selection. Look sets size, alignment, anchor,
  timeout and lines. What shows controls Windows keys, outcomes and click rings. See Using it above.

Numbers save when the field loses focus or on Enter, clamped to their range.

**Search** (`SettingsWindow.Find.cs`, `SettingsIndex.cs`). A "Search settings" box at the top of the page list; Ctrl+F
focuses it from anywhere in the window (not while a hotkey field waits for keys). While it has text, the page area shows
the matching settings instead of a page, grouped under a heading per page (the page with the best match first), each
with its name (matched letters in the match colour) and under it its section and either a snippet of its description
around the matched word or "matches “colour”" for a word from its keywords; a live status line says how many settings
on how many pages, or that none match. Down moves into the list (Up on its first row goes back); Enter in the box opens
the first (selected) hit, Enter, Space or a click on a row opens that one: its page shows, it scrolls into view, takes the
focus (a list or a panel: its first control; a hidden or disabled one: the first control after its section header) and
a band with an accent bar marks it for 2.5 s. Esc clears the search; Esc on an empty box closes the window; picking a page
in the list ends the search.
- **What it searches:** `SettingsIndex.All`, one row per setting: its control (`x:Name`), the `settings.json` keys it writes
  (none for GlazeIndex's own settings, present mode's on/off and the Clear buttons), other words that find it (synonyms:
  "colour color hex", "narrator nvda") and a title for lists, which have no name of their own. Page, section, name and
  description come from the window. The 17 provider rows and each plugin's row are added from their own tables.
  Built at the first search and again when the plugin rows change.
- **Shared names** (`SettingLinks.cs`). Each descriptor has a short launcher label and optional alternatives.
  A precomputed lookup matches names, dotted keys, configuration phrases and unambiguous partial names without
  loading WPF. Explicit plugin requests such as `manage My Editor plugin` check local plugin names and IDs.
  All and Commands offer at most one jump, outside Home, loose search and workspace targets. These navigation
  rows carry no usage history. Ordinary search skips the full UI descriptions.
- **Matching** (`SettingsSearch.Find`). The shared destination goes first when present. For other hits,
  every word of the query must be in the name, section, page title, keywords or
  description, at a word start (words of 3 letters or more anywhere: "board" finds Keyboard). All words in the name rank
  first (by the launcher's `Fuzzy` quality), then all in the name, section, page and keywords, then hits that need the
  description.
- **Tests** (`SettingsIndexTests.cs`) read `SettingsWindow.xaml`: every indexed control is on exactly one page and in the
  index once, every named check box, field, list and button on a page is indexed or listed as part of another
  (`SettingsIndex.NotSettings`), every leaf key of a default `settings.json` is behind a control (except
  `SettingsIndex.KeysWithoutControl`: `version`, `fileIndex.exePath`) and every index key exists, old and
  new page names resolve, and the matching.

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
     get an unused index of their own, group N → N-1; never a shared one, see the change log, 2026-12-24) and reloads the config if anything changed. Atomic replace; the old file is restored if GlazeWM
     rejects the new one. A config without all six anchors (a hand-made one, for example
     `- { name: '11', bind_to_monitor: 0 }` per workspace) keeps its form: the manager sets each group workspace's own
     `bind_to_monitor` number instead (block or flow style; an anchor on an entry is set too, and an alias must point at
     an anchor of the same group), and only those digits change (`WorkspaceBindings.cs`). The first time it edits such a
     file it saves it next to itself as `config.yaml.before-workspace-bindings-<yyyyMMdd-HHmmss>` (once per file). A config
     it can't set (no group workspace with a number, an alias shared across groups, a one-line list) is logged once as an
     ERROR saying what to change, not on every sync.
  2. **Merges** workspaces whose group has no monitor into the same slot of group 1 (`22` → `12`). If that slot isn't
     active, the workspace is renamed (`update-workspace-config --name`), which keeps its layout; otherwise its windows move.
  3. **Restores** merged windows when their monitor is back: windows still on the workspace they were merged into go back;
     windows the user moved since stay. A merged workspace that holds only those windows is renamed back.
     The memory is `%LOCALAPPDATA%\GlazeLauncher\workspace-merges.json` (window ID → origin and target), so it survives a
     launcher restart, but not a GlazeWM restart (window IDs change).
  4. **Opens a workspace on a monitor that has none** (GlazeWM can leave one after an error, and then refuses to move
     workspaces there), then moves active workspaces that sit on another group's monitor to their own with `move-workspace --direction` (whole
     workspace, layout kept), one neighbouring monitor per step.
  5. **Re-tiles windows the display change maximized.** Some apps maximize themselves when the screen setup changes (seen
     with Chrome), and GlazeWM takes a maximize as fullscreen, so the window covers its workspace and new windows tile behind
     it. Window states are captured at the first `monitor_*` event of a burst (the client's snapshot is still from before
     it); windows that were tiling then and are fullscreen now get `set-tiling`. If an app maximized itself before GlazeWM
     reported the monitor change, this misses it (Alt+F twice fixes it by hand).
  6. **Removes workspaces left empty by a merge.** On each workspace focus GlazeWM deletes one empty hidden
     workspace, the first it finds, so the manager focuses the workspace you were on until they're gone (`DropEmpty`).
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
| `WindowPreview.cs`, `PreviewWindow.cs`, `MainWindow.Preview.cs` | The preview beside the launcher. `IPreviewSubject`: a window (`PreviewTarget`) or a clipboard entry (`ClipboardPreviewTarget`), compared with `Equals`. `PreviewTargets` (pure, tested): which window a result previews (`ResultItem.Preview`, set by the providers), with a note for a background tab or an app with several windows. `PreviewFit` (pure, tested): right, left or below the launcher in physical pixels, from its rectangle, the work area, the DPI scale and the window's shape; `PreviewTiming`: 150 ms before the first preview, 60 ms to swap or hide. `PreviewWindow`: an opaque WPF window (a DWM thumbnail draws into an HWND's client area), owned by the launcher, topmost, `WS_EX_NOACTIVATE \| TRANSPARENT \| TOOLWINDOW`, `WM_NCHITTEST` → transparent; one thumbnail registered at a time (the new one before the old one goes, so a swap doesn't blank), the source cropped to the window's visible frame (`DWMWA_EXTENDED_FRAME_BOUNDS`), the caption from the window's title and process. Cloaked windows (other workspaces) still have their content in DWM. `PreviewWindow.ShowContent`: the same frame with a clipboard entry's view where the thumbnail goes (no thumbnail registered; text, image, a white RTF page through `TextRange.Load`, a note and a footer; the shape from the content). `MainWindow.Preview.cs`: follows `Results.SelectionChanged` with one `DispatcherTimer` (a window row's `Preview` first, else its `ContentPreview` when `preview.clipboard` is on; content is loaded by `Task.Run` and shown only if the row is still selected), hides with the launcher, placed again after `PlaceOn` and on the launcher's `WM_SIZE` (its height follows the results; `SizeChanged` comes before the HWND has resized), and again when `#` opens or closes another window's actions. A `PreviewTarget` may carry a `PreviewPicture` (`Picture`; a background tab's screenshot, `TabCaptures.cs`, or a plugin's): `MainWindow.Preview.cs` shows the window while it's fetched off the UI thread, then `PreviewWindow.ShowPicture` (an `Image` in the thumbnail's place; `DecodePicture`: PNG or JPEG, at most `PreviewPicture.MaxSide`). The thumbnail, content and picture modes replace one another. Content mode takes the mouse (`WS_EX_TRANSPARENT` off, `WM_NCHITTEST` normal) but still answers `WM_MOUSEACTIVATE` with `MA_NOACTIVATE`, so the launcher stays active; `DeactivationGuard` also stays open if the preview or the image view ever becomes the foreground. |
| `PreviewText.cs`, `PreviewTextView.cs` | The clipboard preview's selectable text. `PreviewText` (pure, tested): the source's lines with their own breaks, a line's highlighted and plain runs, a (line, offset) point as a source offset, the selected text, the word and line at an offset. `PreviewHighlights` (pure, tested): the search words' ranges by the clipboard search's rules, at most 400, merged. `PreviewTextView`: a read-only `RichTextBox` that is never focusable (WPF's own mouse selection returns when it can't take focus), a paragraph per line, its own mouse selection (`GetPositionFromPoint`, mouse capture, auto-scroll at the edges) and its own selection painting (an adorner with a rectangle per visual line: WPF paints a selection only in a box that has had keyboard focus), thin dark scroll bars, no-break spaces shown as spaces so lines wrap; an RTF page uses the same view (highlights applied with `TextRange.ApplyPropertyValue`, reloaded when the words change). `PreviewWindow.SelectedText(id)` feeds the clipboard provider's `PreviewSelection`. |
| `ImageViewWindow.cs`, `ImageZoom.cs`, `MainWindow.ImageView.cs` | The large image view. `ImageZoom` (pure, tested): scale in DIPs per image pixel, fit (at most 1:1), 1:1 from the DPI, zoom around a point, pan bounded by the image's edges, centred on an axis where it's smaller than the view. `ImageViewWindow`: layered (`AllowsTransparency`), topmost, owned, `WS_EX_NOACTIVATE`, over the monitor's work area; `HandleKey` while open (`MainWindow.HandleKey` hands it every key first); nearest-neighbour scaling from 2× actual size. `MainWindow.OpenImageView` reads the full image off the UI thread (`ClipboardPreviewTarget.Full`, at most 8,192 px wide), announces it through the live region and closes it when the launcher hides. |
| `TabCaptures.cs` | Screenshots of browser tabs for background tabs' previews. `TabCaptures`: by window handle and tab runtime ID, with the title (shown only while it's the same), JPEG bytes and time; `AfterRead` (each tab read: drop pictures of tabs and windows gone, queue every window's front tab unless captured with that title in the last 30 s), `FocusLeft` (GlazeWM's `focus_changed` left a browser window: its front tab read with `BrowserTabReader.TabsOf`, then captured), `Store` (2 h max age, then least recently used beyond 40 pictures or 8 MB), `PictureFor` (a `PreviewPicture` keyed by the capture, whose `Fetch` returns the bytes from memory), `Clear`; private windows never; one below-normal thread of its own. `PrintWindowCapturer`: `PrintWindow(PW_RENDERFULLCONTENT)` into a 32-bit DIB, refused when minimized or blank (`IsBlank`), cropped to `DWMWA_EXTENDED_FRAME_BOUNDS`, scaled to 720 px wide, JPEG quality 80 (`Encode`; about 35 ms and 30 KB for a 1900×1000 window). Wired in `App.Composition.cs` (`preview.enabled` and `tabCaptures`; off clears). The picture display (`PreviewTarget.Picture`, `PreviewWindow.ShowPicture`) is shared with the browser extension's pictures. |
| `TrayIcon.cs` | The notification-area icon: `Shell_NotifyIcon` (`NOTIFYICON_VERSION_4`) on a hidden 0×0 tool window of its own (`HwndSource` "GlazeLauncher tray"), a native popup menu (`TrackPopupMenuEx`), and the icon drawn with WPF at the taskbar's small-icon size (`GetSystemMetricsForDpi` at the taskbar window's DPI) and handed to Windows as a PNG icon (`CreateIconFromResourceEx`). Added again on `TaskbarCreated` (Explorer restarted, or it started before the taskbar) and redrawn on a display or DPI change; the tooltip follows the hotkey (`HotkeyService.StatusChanged`) and shows the session status while Present mode is on; the menu's Present mode item is checked then. `App.OnTrayCommand` runs the choices; `Notify` shows a notification (a warning, or information for the restart notice). `GlazeLauncher.ico` (the exe's `ApplicationIcon`, which the Start menu shortcut shows) holds the same drawing at 16–256 px, written once from `RenderPng` (2026-12-16); draw it again if the mark changes |
| `PresentKeys.cs` | Global chord matching and the allowlist for GlazeWM command captions. The private Keys view still has full details. |
| `PresentInput.cs` | `KeyTracker` (pure, tested): key events → chord presses; drops synthetic keys, modifier-only presses and auto-repeat (a held key's key-down within 1.1 s of its last one; a longer gap means a missed key-up), and modifiers `GetAsyncKeyState` says are up. `InputHooks`: `WH_KEYBOARD_LL` and (for the ripple) `WH_MOUSE_LL` on one thread of their own with a message loop; each hook procedure only `PostThreadMessage`s the event to that thread and returns `CallNextHookEx`, so matching runs after the key has gone on. `Reinstall` puts them in front of hooks installed since (GlazeWM's, after a GlazeWM restart: its hook swallows the keys it binds). Nothing about keys is logged |
| `PresentLines.cs` | The bounded queue clears previous outcomes on repeat. The snapshot tracker detects numeric workspace and focus changes. |
| `PresentOverlay.cs` | `ClickThroughWindow`: a transparent WPF window (`AllowsTransparency`) made click-through and never activated (`WS_EX_TRANSPARENT \| LAYERED \| TOOLWINDOW \| NOACTIVATE`, `WM_NCHITTEST` → transparent, `WM_MOUSEACTIVATE` → no), placed in physical pixels and raised above other topmost windows with each line. `PresentCard`: one line drawn in `OnRender` (Refined Steel colours, `ChamferBorder.Shape` keycaps with a heavier bottom edge, the newest with the selected-row gradient and accent bar; older ones dim their content). `PresentOverlay`: a band across the monitor's work area (bottom: 24 DIP up, plus 48 when the work area reaches the screen's edge, for an auto-hiding taskbar; top: 44 DIP down, under the bar), the roll (a new card rises 16 DIP in 180 ms, the others slide 220 ms, one past the limit slides out), the ×N pulse and the idle fade (400 ms). `PresentBadge`: the PRESENTING chip. `ClickRipples`: four small reused windows |
| `Motion.cs` | `Motion.On` (Windows' "Show animations" and `accessibility.reduceMotion`) for the launcher and present mode; `Motion.To` / `Hold`: with motion off, an animation that jumps to its end but keeps its length, so `Completed` handlers run as before |
| `Displays.cs` | The connected displays (`EnumDisplayMonitors` for bounds, scale and primary; `QueryDisplayConfig` / `DisplayConfigGetDeviceInfo` for each monitor's device path and EDID name), `DisplayInfo.Label`, `Position` (left / middle / right), `Resolve` (`presentMode.display` → a display, or follow focus; a missing one is reported, never guessed from the model) and `RippleShows` |
| `MainWindow.Presentation.cs` | Converts accepted launcher gestures and action IDs to fixed captions. Only the selected operation supplies the caption. |
| `PresentMode.cs` | Session state, input availability, pause key, synthetic preview, last-card replay, display loss, Zebar signals and the latest action reply. |
| `WorkspaceManager.cs` | Workspace groups, the monitor you're on, Alt+N / Alt+Shift+N, and syncing workspaces to monitors (see Workspace manager). Writes the config GlazeWM reads (`KeyCatalog.ConfigPath`: `GLAZEWM_CONFIG_PATH` when set); only a reload GlazeWM refuses reverts it, one it doesn't answer keeps the file and the sync retries in 2 s; Ctrl+Alt+R goes ahead when Windows and GlazeWM never agree on the monitor count |
| `GlazeClient.cs` | WebSocket client for GlazeWM IPC `ws://127.0.0.1:6123`: `sub --events …`, `query monitors`, `command [--id X] …`. On any event it re-queries the tree (80 ms debounce), forwards `window_managed`, and raises `EventReceived` and `ConnectionChanged`. `focus_changed` also raises `FocusChanged` with the focused window's handle straight from the event (0 for a workspace), for the focus border. `binding_modes_changed` raises `BindingModesChanged` with the active mode names (no re-query); `App` toggles the launcher when `IsSignal` finds `glazeSignalMode` among them. `WmSnapshot.TargetMonitor` is the monitor a one-digit `@N` refers to. `WmWindow` keeps id, handle, title, process, workspace and focus, not the window state; `WindowStateAsync` queries one window's state on demand |
| `SignalGate.cs` | One toggle per key press from GlazeWM's binding-mode signal: ignores a signal that arrived while the open or close it caused was running (`Changed` says when it finished), signals within 250 ms of the launcher actually showing or hiding, and auto-repeat while open or after a signal closed it (no key-up in the launcher and no gap longer than the `KeyboardDelay` repeat delay plus 150 ms since the previous signal, or since the show or hide when later) |
| `ShowTiming.cs` | Step times of an open or close (`Step`, `Finish`, `Describe`), with the UI thread's CPU time (`ThreadCpu`), page faults and full GCs; logged when 100 ms or more, the latest kept for `debug:showtiming`. `MainWindow.WarmUp` (start, unlock) logs one too |
| `ShellIndex.cs` | Refreshes the app catalog and known folders on the background STA thread. Checks Store package status while indexing apps and re-indexes on open if the index is older than 2 min. Marks each `AppEntry` as packaged, whether it can run as administrator (`CanElevate`) and whether its shortcut passes arguments (`HasArguments`). |
| `AppMatcher.cs` | `AppMatcher`: the best app for a window's IDs when several share them (see "Matching a window to an app"); `TerminalShells`: the shell in a Windows Terminal window's active tab, from its title |
| `KnownFolder.cs` | Resolves the standard per-user folder IDs with `SHGetKnownFolderPath` and publishes the folders Windows can resolve |
| `Sections.cs` | The two tables behind scopes and sections: `Scopes.List` (each chip's name, prefix, placeholder, footer word, the kinds it shows, whether it mentions `*`) and `Sections.All` (each built-in section's settings key, kind, title, "Show all" scope, the provider switches behind it, the rows Settings offers). `Scopes.Includes`, the home footer, `SectionOrder.Default`, the engine's sections and the Settings › Search & ranking page read them |
| `Matching.cs` | Query parsing (`@N`, the loose `*`), `SearchTerms` (the query's words, split once per keystroke), `TextMatch` and fuzzy match tiers and character positions (`Fuzzy`: words in order, words in any order, words across title and subtitle) |
| `ResultItem.cs` | The result row's model (`ResultItem`: title, subtitle, icon, badge, preview targets, actions) and `ResultIcon` |
| `Search.cs` | `SearchEngine`: merged ranking (provider switches, section sizes, home limits and ranking options from the settings; each section's best few kept, title before subtitle; the usage boost, pinned or latched first, `TopHold` applied to the first row; `LastTopId`, `LastCandidates`; each row's `Explain`; Ctrl+K › Ranking added by `ActionsFor`), the available scope chips, shared result model (`MatchedAlias` for the tag, `AliasKey` / `AliasTitle` for the alias actions, which `SearchEngine.ActionsFor` adds; alias rows from `IAliasTargets.AliasResults`, also for a kind kept out of All; `SourceIconPath`/`SourceIcon` for the "app it lives in" badge, which any provider can set and `MainWindow.LoadIcon` loads through `IconCache`), `WindowIdentity` |
| `SearchProviders.cs` | `ISearchProvider` contract and the compiled-in app, window, folder, command and go-to-workspace providers. A `Pinned` result is shown above all ranked results. `SearchContext.AliasHits` holds the query's alias matches (computed once per search); `WithAlias` picks the better of name and alias match. The window provider keys a window's aliases to its app (`app:`) or `win:<process>` |
| `ResultActions.cs`, `ActionKits.cs` | `ResultAction` (title, glyph, callback, optional shortcut, submenu, flags, Shift variant), `KeyChord`, `ActionContext` (snapshot + resolved `@N`); `ActionKits.cs`: the shared app, window and workspace-slot action sets providers compose. `ResultConfirmation`: the result list's second Enter (arm, run, cancel, `Carry` through late results) |
| `WindowsActionSearchProvider.cs` | The Windows actions (`WindowsAction` table: title, glyph, other words, confirm title), matching, availability (sleep, hibernate, the Recycle Bin, refreshed on open) and `ActionFor` (Confirm, RestoreFocus, Destructive flags); the firmware row only with UEFI |
| `ProcessTable.cs` | The process list for `&`: `ProcessRecords.Parse` (x64 `SYSTEM_PROCESS_INFORMATION`, the collector's offsets; a damaged list keeps what came before), `ProcessTable` (`Prime` on open, `Want` from each search: a sample now when stale, then a timer while the list keeps asking; CPU against a baseline at least 300 ms old; details cached per PID and start time; `Forget` after an end), `Win32ProcessSystem` (`NtQuerySystemInformation`, `QueryFullProcessImageName`, token user and `TokenElevation` with limited rights, `TerminateProcess` after a start-time check) behind `IProcessSystem` |
| `ProcessSearchProvider.cs` | The Processes provider: rows (per program or per process, mine only unless `processes.showAllUsers`, a typed PID first, CPU-then-memory order with nothing typed), their actions (window rows from `ActionKits.Window`, Show its windows ›, Instances ›, copies, End process / all instances / tree, Restart Windows Explorer), `End` (children first, protected skipped, a refusal as `ActionFailedException`), and `ProcessProtection` (the desktop's own and Windows' processes) |
| `SettingsPages.cs` | The Windows Settings pages and classic tools table (`SettingsPage`: titles by build, category, target, keywords, min/max build, System32 file, canonical name, admin, Start menu), category names and glyphs |
| `SettingsCatalog.cs` | Which pages show (`SettingsCatalog.Available`: build, the Settings app's page names, battery, tool files, policies), reading the `ms-settings:` names from the Settings binaries (`ScanPageNames`, `Trusted`), `SettingsPolicy` (NoControlPanel, SettingsPageVisibility, DisallowCpl, RestrictCpl), `WindowsSettingsSystem` (the real reads), `ShellSettingsOpener` (ShellExecute, `runas`, consoles through `mmc.exe`) |
| `SettingsPageSearchProvider.cs` | The `$` provider: the shown pages (environment once, policies on each open), matching by title, other names and keywords (shown in the subtitle), All's limits, actions (Open / Open as administrator, Run as administrator, Copy link / command), alias names |
| `Calculator.cs`, `CalculatorSearchProvider.cs` | The calculator: a recursive-descent evaluator over a span (decimal, double fallback, no allocations but the result), formatting (15 significant digits, grouping, hex, binary, byte units), the All pre-check; the `=` provider (the pinned row, the error row, `ans`, Copy / Paste / Copy expression / hex / binary) |
| `WindowsSession.cs` | `IWindowsSession` (the test seam) and `WindowsSession`: `LockWorkStation`, `SetSuspendState`, `ExitWindowsEx` after enabling `SeShutdownPrivilege` (hybrid when `HiberbootEnabled`), `SHEmptyRecycleBin` on its own STA thread, `SHQueryRecycleBin`, `SC_MONITORPOWER` posted to the launcher's window, Modern Standby from `GetPwrCapabilities` (`AoAc`); also `shell:RecycleBinFolder`, lock then screen off, `GetFirmwareType` and `shutdown /r /fw /t 0` through `Actions.TryRunAs` (UAC) |
| `ClipboardHistory.cs` | `ClipboardEntry` (text, image or files; only the first 8 KB of text in memory), `ClipboardCapture`, `ClipboardHistory` (one writer thread fed by a queue: batched transactions, then the limits; the in-memory cache of the newest 2,000 and pinned entries; `Configure` for the switch and `keepAfterRestart`; `Flush` / `Shutdown`; `Older` and `SearchDatabase`: the full-text search on a background task, newest query only, paging within a 40 ms budget, `Changed` when hits arrive; `FullText` for pasting), and in `ClipboardLegacyImport.cs` `DpapiClipboardVault` (reads the older `clipboard.dat` once, through `Dpapi`; to be removed once every PC has moved, see the backlog) |
| `ClipboardStore.cs` | The SQLite store (`clipboard.db`, WAL, incremental auto-vacuum, small columns before the text; schema version 2): upsert by SHA-256 (a repeat gets a new, higher id: id order is recency), a contentless FTS5 trigram index with the id as rowid, a text copy's HTML and RTF in `entry_formats` (by entry id, compressed; a repeat replaces them; the rows' `Rich` flags from its index; version 1 databases get the table added, rows kept), PNG files named by hash, eviction by size (estimated per entry from the database's share per text byte), count and age, clears, merge + incremental vacuum + checkpoint after deletes, a read-only connection for searches; `PrivateAcl` (user, SYSTEM, Administrators; not inherited) |
| `RichText.cs` | `RichFormat`, `StoredFormat`, `RichFormats` and the pure helpers: trimming the NUL padding, the CF_HTML header's offsets (`Fragment`, `Document`), `IsWrapperOnly` (no formatting tags, `style` or styled classes), Brotli compression (quality 5, only when it saves space), the 8 MB limit per format |
| `ClipboardPreview.cs` | `ClipboardPreviewTarget` (a row's `ContentPreview`, equal by entry id, with its loader), `ClipboardPreviewContent` and `ClipboardPreview.Build` (off the UI thread: the first 200 lines / 20,000 characters through `ClipboardHistory.TextHead` with the footer, `LooksLikeCode`, the image decoded through `ClipboardImages.LoadFile`, the first 30 files, a rich entry's RTF up to 512 KB or the HTML note, the shape `TextAspect`) |
| `ClipboardImages.cs` | On the writer thread: the size from a PNG or DIB header without decoding, decoding (`CF_DIB` gets a BMP file header), a hash of the pixels as BGRA (PNG and bitmap copies of a picture hash the same), PNG encoding, the 64 px thumbnail; `Load` for a row's thumbnail |
| `ClipboardListener.cs` | `AddClipboardFormatListener` on the launcher window; `WM_CLIPBOARDUPDATE` only wakes the reader thread, which opens the clipboard (`OpenClipboard(NULL)`, retrying while another program holds it), skips the private formats and `excludedApps`, reads `CF_HDROP` (`DragQueryFile`), else `CF_UNICODETEXT` (with `HTML Format` and `Rich Text Format` up to 8 MB each when `richText` is on), else the `PNG` format or `CF_DIB` as raw bytes, and the owner's program name |
| `ClipboardPaster.cs` | `ClipboardPaster` (set the clipboard, wait for the previous window, Ctrl+V) with the test seams `IClipboardWriter` (text; text with HTML and RTF in one data object, the bytes as read; image: bitmap + `PNG`, files: drop list + `Preferred DropEffect` copy) and `IPasteInput` (`Win32PasteInput`: `SendInput`) |
| `ClipboardSearchProvider.cs` | Clipboard entries as results (the `"` scope): the cache matched at once, then the database's hits for the same query (checked again if they're for an earlier one); matching anywhere (no subsequence), images and files by their search text; the one-line title and snippet, the subtitle, thumbnails (decoded once, a few hundred kept), the Pinned and Rich badges; pinned first then newest for an empty `"`; actions (Paste, Copy only, Pin / Unpin, Delete entry, the clears). `ClipboardCommandProvider`: the three "Clear clipboard history" commands under `>` (Commands), on the same switch |
| `SearchHistory.cs` | Recent searches' store: `search-history.db` (SQLite, WAL, `secure_delete`, a `wal_checkpoint(TRUNCATE)` after deletes, `PrivateAcl`), read once at start into a newest-first list replaced on each change; record (the same normalized text and scope moves to the top), trim to `search.recentSearchesKeep`, delete, clear; writes queued in order on a background task. `ScopeToken`: a built-in scope by name, a plugin search by its key |
| `RecentSearchProvider.cs` | Recent searches as results (the `;` scope): newest first for an empty `;` (and the home section), matching the text or the opened result's title; the row's actions (Search again, Open again with `ResultAction.ThenScope` / `ThenOpen`, Copy, Remove, Clear). `Remember` decides what's recorded after `Actions.Committed`. `RecentSearchCommandProvider`: "Clear recent searches" under `>` |
| `PluginProtocol.cs` | The plugin protocol's data ([`plugins.md`](plugins.md)), parsed and checked without I/O: declarations (searches, types, actions, allowed shortcuts and prefixes, base types and their built-in ids), items (lengths cut, invalid ones dropped one by one, paths and URL schemes checked), window references, manifests |
| `PluginConnection.cs` | JSON-RPC 2.0, one compact message per line, over a pipe or a process's stdin/stdout: a reader task handing messages over in order, requests with timeouts and `$/cancelRequest`, replies, and closing on an over-size line (8 MiB), 10 bad lines a minute, or a write that doesn't get through in 5 s |
| `PluginHost.cs`, `PluginHost.Stdio.cs` | The plugin host: the pipe `GlazeLauncher.Plugins` (this user only, network denied, up to 32 connections), `initialize` within 5 s (declaration checked, merged with a manifest for stdio), instances per plugin id, pushed lists applied at most every 100 ms, query and invoke requests (invoke waits 1.5 s; errors become `ActionFailedException`, -32002 hides the item), `preview` requests (3 s, cancellable), the processes whose built-in rows a connected plugin supersedes (`SupersededProcesses`, read by `BrowserTabSearchProvider`), the providers (prefixes by plugin id, settings overrides), switches (`setEnabled`), statuses for Settings and the `plugins` pipe command; in `PluginHost.Stdio.cs`, the manifest folder (scan, watcher, last good version) and `PluginRunner` (start without a shell in a job object, stderr to the log, idle stop, 3 crashes in 10 min stop it). `JobObject` ends stdio plugins with the launcher |
| `PluginSearchProvider.cs` | One provider per plugin search (`IScopedProvider`: its own scope chip and section; `PluginKinds` gives it a scope and kind number above 1000): pushed items matched by title and keywords (substring or better, below the title), home and own-scope listing in the plugin's order, query mode in the background like file search. `PluginActions` builds an item's actions (plugin actions with `WaitForReply` and `Then`, the base's built-ins through `ActionKits`); `PluginWindows` resolves window references among GlazeWM's windows or all visible ones |
| `Settings.cs`, `SearchSettings.cs`, `SettingsStore.cs` | `LauncherSettings` and the per-area settings classes; `SearchSettings.cs`: `SearchSettings`, `SectionOrder`, `ProviderSwitches`, `SectionSizes` (the switches and sizes each read one table, `ByKey` / `ByKind`); `SettingsStore.cs`: load, normalize, watch, atomic save of `settings.json` (the move retried 3×; a save that still fails changes nothing and `Update` returns false). `Changed` always carries `Current`, one event at a time and in order |
| `Hotkey.cs` | `LauncherHotkey` (parse, format and check the hotkey text), `HotkeySpec` (which setting a service owns and its texts: `Launcher` for `hotkey`, always set, Alt+Space as the fallback; `Keys` for `cheatSheetHotkey`, optional) and `HotkeyService` (registers it on the launcher window, retries every 5 s while another program holds it, applies changes from the settings window and hand edits, releases it while the settings window waits for new keys; `TryChange(null)` turns an optional key off; `Conflict` refuses the other service's key) |
| `FeatureCatalog.cs` | The feature catalog (roadmap D1): `FeatureDefinition` (stable id, title, summary, category, words, examples, key id, route, action id, risk, availability, and its everyday words `Intent`: verbs, objects, qualifiers, phrases), typed `FeatureRoute`s that only prepare a view, the built-in table and one entry per plugin scope. Help searches it |
| `FeatureMatcher.cs` | Everyday questions to features (roadmap S2): `FeatureWords` (how text is read: Unicode-normalized, split at punctuation, at most 256 characters and 24 words, a few compounds, light stems, shared meanings, numbers, filler, negation, "here"; `OneEdit` for typos) and `FeatureMatcher` (per catalog, the per-feature parts kept per feature: literal shortcuts and the exact title 100, else verb 30, object 25, qualifier 20, phrase 15, up to 10 for the words it knows, +5 for what's selected, −40 for the opposite direction; `FeatureMatch` keeps the parts and the typed words used). Pure: never runs or prepares anything |
| `FeatureOffers.cs` | "How to…" in All (roadmap S3): `Eligible` (plain words in All, no syntax, no alias), `Pick` (score 60, lead 15, two signals, no negation or both directions) and the row. `SearchEngine.Offer` calls them after the ordinary rows |
| `LauncherKeys.cs` | The one key table: `LauncherKeys` (every key inside the launcher with the state it needs; `Match` answers `HandleKey`, `All` lists them for the Keys list and Help, `Footer` the footer parts), `Chords` (the chords results share, `WithShared` adds Ctrl+C and Ctrl+Shift+E) |
| `KeyCatalog.cs` | The cheat sheet's data (from the older launcher's `ShortcutCatalog`): `KeyEntry` (combinations, title, group, source, commands), `KeyCatalog.LoadGlazeConfig` (YamlDotNet over `config.yaml`: `keybindings` then each `binding_modes` entry, groups from the comment above, `Describe` titles, `KeyLabel` keycaps, skips what drives the launcher), `LauncherKeys` (the launcher's keys from its settings; `InLauncher` is the in-launcher key list, kept in step with `MainWindow.HandleKey` by hand) and `KeyCatalogCache` (time + size + signal-mode stamp; parses only when it changed; `Error` for a missing or invalid file) |
| `KeySearchProvider.cs` | The Keys scope (`!`): the list order (global launcher keys, GlazeWM's, in-launcher keys) as a rank for the empty query, matching on title, keys, commands, group and source, a pinned error row, `ActionsFor` (Run with `RestoreFocus`, Copy keys, Copy command; an inert row for launcher keys) and `RunAsync` (each command as written, through `GlazeClient.RunCommand`, stopping at the first refusal). `RefreshAsync` checks the config on each open on a pool thread |
| `KeyboardLayout.cs` | `KeyboardLayoutSwitcher`: switches to the first installed English layout once the launcher has focus (`ActivateKeyboardLayout`; the previous language is read from the launcher's own thread, which now holds the shared language), and on hide restores it per `DecideRestore`: not if the user changed it while open, not in per-window language mode; if focus already moved, posts `WM_INPUTLANGCHANGEREQUEST` to the new foreground window too. `MainWindow` calls `Apply` at Input priority after showing and `Restore` before hiding |
| `OpenWith.cs` | Open with ›: rules for a file, the Enter rule, Windows' handlers (`SHAssocEnumHandlers`, `IAssocHandler`), Choose an app… candidates, `AddRule`; `OpenWith.Shared` is what `ActionKits.File` uses; Choose an app's grouping and ranking (`GroupCopies`, `ExeRank`) and the solution IDEs (`SolutionIdes`) |
| `ActionFilter.cs` | The Ctrl+K filter: candidates (rows and one level of submenu rows) matched, word starts first (`navigation.wordStartActionFilter`), looser matches when none |
| `KeysTip.cs` | `KeysTipSearchProvider`: the first-run tip row (`home.keysTip`), pinned on All's home screen, `NotDefault` so it never takes the first selection |
| `WebSearchProvider.cs` | `??` web search: the pinned row in the Files scope, `search.webSearchUrl` checked and filled (`UrlFor`); `FileSearchProvider` skips those queries |
| `ExplorerFolders.cs` | `folders.openIn = tab`: `Decide` (pure: an Explorer tab showing the folder, preferring this workspace, then a shown one; else a window for a new tab in that order; else a new window), `OpenAsync` (reads the tabs live, then `Actions.FocusWindow` and `ExplorerTabs.SelectAsync` / `OpenInNewTabAsync`, falling back to the result's own new-window open). `ExplorerFolders.Shared` is what `ActionKits.OpenFolder` reads; in `window` mode the folder actions are the same objects as before |
| `SettingsWindow.xaml(.cs)` | The settings window (see Settings window); partial files by area (`SettingsWindow.General.cs`: the controls once on General and the number fields; `.Search.cs`: Search & ranking, Browser & tabs, Files & folders; `.Clipboard.cs`, `.Present.cs`, `.OpenWith.cs`, `.Aliases.cs`, `.Plugins.cs`, `.Index.cs`; `.Find.cs`: the search box); check boxes save through `SaveToggle`, to the status line of their page |
| `SettingsIndex.cs` | The settings window's page list (`SettingsPageList`: key, title, glyph, panel, status line, other names; `Resolve`), every setting's control, `settings.json` keys and keywords (`SettingsIndex`), and the search's matching (`SettingsSearch.Find`, pure) |
| `BrowserHost.cs` | `BrowserHostSetup.Refresh` (at start, in the background): when the browser extension's host is registered, copies `GlazeBrowserHost.exe` (repository folder `browser-host/`) from the launcher's folder into `%LOCALAPPDATA%\GlazeLauncher\browser-host\` (a running copy renamed aside, deleted later) and moves a manifest that still names `GlazeLauncher.exe` to it; `IsBrowserLaunch`: an old manifest started the launcher, which then does the same and exits |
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
| `FrontWindow.cs` | The window in front when the launcher opened: `FrontWindowSource.Capture` (from `MainWindow.ShowLauncher`; `Resolve` runs on a worker thread, waited for at most `CaptureWait` (30 ms), else `Resolved` fires when it's done and a newer capture wins; it skips the desktop, taskbars, Start and the launcher's own process behind `IWindowFacts`, and `Win32WindowFacts` never sends the window a message: `Native.StoredWindowText` (`InternalGetWindowText`), `Native.ProcessExePath`; reads Explorer's folder and selection in the background and raises `Changed`, a later capture winning), `Item` (the row, `ResultItem.OpensActions`), `FrontWindowSearchProvider` (the `@N` move row and the home row, pinned, All only). `ActionKits.FrontWindow` builds its actions (GlazeWM commands by `--id`, so the window needn't have focus; `Actions.ToggleFloating`, `ToggleFullscreen`, `Minimize`, `SetShownOnTop`, `OpenInVsCode`). `MainWindow.OpenFrontActions` (`#`), `App.MoveSlot` (Alt+Shift+N while open) |
| `ExplorerTabSearchProvider.cs` | Explorer tabs as results: refreshed on open like browser tabs (no COM call without an Explorer window), matched by name then path, actions from `ActionKits.ExplorerTab`; Enter runs `Actions.FocusWindow` (switching workspace) and then selects the tab |
| `ShellLink.cs` | `IShellLinkW` (from the older launcher): `ReadTarget` (the stored path, the saved attributes' directory flag and the icon file, without `Resolve`), `Create` (tests) |
| `ShortcutFolders.cs` | `Shortcut` (name, file, `ShortcutKind`, target, `IsNetwork`, icon path, group, badge; `Key` = `shortcut:<file>`), `IPathProbe` (the only file-system questions about a target; tests record them), `ShortcutFolders` (the older launcher's reader: `Scan`, `Read`, `IsFolderTarget`, `ReadUrl`, `IsNetwork`: UNC or a `GetDriveType` network drive; per-file cache by write time) and `ShortcutFolderIndex` (scans on the shell STA worker, at start, when `indexedFolders` changes and 500 ms after a `FileSystemWatcher` event; `CheckRootsAsync` on each open for folders that appeared; `Changed` → `MainWindow.RefreshResults`) |
| `ShortcutSearchProvider.cs` | Shortcut results (see Using it): match, subtitle, badge, icon (none for network), `BrowsePath` for local folders; `ShortcutActions.For` per kind, reusing `ActionKits.OpenFolder`, `ShellMenu`, `FileExtras` (the file kit after its Enter actions), `ShowInFolder` and `CopyPath`; `Open` (ShellExecute on a pool thread), `OpenInExplorer` (network folders) |
| `Actions.cs` | What actions do: `Run` (runs the action, then records the pick with its `PickContext` only when it worked: an exception, a cancellation or what the action marks on its `ActionOutcome` (a declined UAC prompt, a window or tab gone) records nothing; `RunWaiting` and `Commit` for actions the window waits for; logs failures), launch, `LaunchOn`, `RunAsAdmin`, `FocusOrCycle`, `MoveWindow`, `CloseWindow`, `EndTask`, `ShowInExplorer`, commands. Open app and window results share a focus path that runs `focus --workspace N` for hidden workspaces, restores a minimized window (Win32 `SW_RESTORE`, then waits up to 600 ms for GlazeWM to stop reporting it as minimized, because focusing it earlier leaves GlazeWM's focus on the previous window), then runs `focus --container-id`. After an `@N` launch, the next matching `window_managed` window (within 15 s) gets `move --workspace N` and uses the same focus path if following. |
| `WindowElevation.cs` | Open another / Restart as administrator on windows (`Actions.Elevation`): `Decide` (which windows get the rows), `OpenAnother`, `Restart` (starts the helper, reports its exit code through `Notify`, shown by `TrayIcon.Notify`), `RestartRequest` (the helper's base64url JSON argument), `RestartHelper.Run` (the elevated side: close, wait, relaunch; `App.OnStartup` runs it for `--restart-elevated` before any instance check), `CommandLine`, and `Win32Elevation` (process queries with limited rights, `TokenElevation`, the command line through `NtQueryInformationProcess`, same-exe children through a Toolhelp snapshot, `WM_CLOSE`, ShellExecute `runas`) behind the `IElevationSystem` / `IRestartSystem` seams |
| `IconCache.cs` | Windows Shell icons (`IShellItemImageFactory`, 48px, alpha kept) loaded on the STA thread. Known folders use `SHGetKnownFolderItem` first, and the cache warms folder icons before app icons at startup. Keeps the 1500 most recently used; a path without an icon is tried again after a minute; network paths (UNC, mapped drives: `NetworkPath.Is`) get no shell icon, so the row shows its glyph. |
| `UsageStore.cs` | The learned order's memory: `Pick` and `PickContext` (what was picked, where), item, group and `ws:N\|key` scores with the kind's half-life, the query → choice pairs (`ForQuery` → `QueryView`: weights, latched, pinned; through `PairIndex`, the pairs by their first letter, and by their first two letters plus the one-letter pairs, in the pairs' own order so the sums equal a scan of every pair; built when needed, dropped on any add, remove or pin change; learning off only looks up the pin), `Boost` (one clock read per search), `Typical` (Kp), `Explain`, pin / unpin / forget / reset, at most `Ranking.MaxPairs` (5,000) pairs (the weakest unpinned go at load and save), the pick log rows, the background flush (1.5 s after a change), `Save` (flush and checkpoint) and the one-time import of `usage.json` (left as it was). Everything is in memory; only `Load` reads the database |
| `RankingMath.cs` | `Ranking`: the constants (half-lives by kind, cap 30, latch 3, credit 1 / 1.5, the 3-point lead, log 90 days / 50,000 rows), `Decayed`, `Saturate`, `QueryWeightFor`, `QueryKey` (12 characters), which kinds are private (clipboard, calculator, env), `KindOf` a key, group keys, `ProfileTabKeys` (profile, page and site) and the salted FNV-1a `Hash` |
| `RankingDb.cs` | `ranking.db` (SQLite, WAL, private ACL): `meta` (salt, `migratedFrom`), `scores`, `queries` (text, hashed item, score, picks, pinned), `picks` (the log); batched upserts in one transaction, `PruneLog`, `Checkpoint` (`wal_checkpoint(TRUNCATE)` after `PruneLog`, on `UsageStore.Save` and on `Dispose`) |
| `RankingActions.cs` | Ctrl+K › Ranking ›: the why line, Rank lower / Rank higher / Always last / Reset rank (`Adjust`, every search), Pin first for / Unpin for the text, Forget for the text, Forget usage (KeepOpen, NoUsage, the same text searched again) |
| `RankAdjustments.cs` | Ranking adjustments: `RankAdjustment` (a `search.rankAdjustments` entry), `KeyFor` (a window → its app, a tab → `AdjustKey`, else the item key), `ForTab` (a site in a browser profile), `Describe`/`Note`, `Clean`, `Set`; `RankAdjustmentIndex` (the steps by key, rebuilt when the settings object changes). The engine sets `ResultItem.RankSteps` and `Ranked.CompareGroup` compares always first/last, then the match level plus the steps, then the steps |
| `RankingSession.cs`, `RankingSummary.cs`, `RankingReport.cs`, `SettingsWindow.Statistics.cs` | In-memory prefix trace and comparison ranks, aggregate counts for Settings and `debug:ranking-report`, and the read-only page. The text report also groups picks by time, learning state and kind. |
| `MainWindow.xaml(.cs)`, `MainWindow.*.cs` | UI, in partial files: showing, hiding and placement (`MainWindow.xaml.cs`), `.Search` (results, footer, icons), `.Browse`, `.Actions` (and `ActionRow`), `.Input` (keys, moving the selection, `NavigationKeys`), `.Motion` (the selection motion), `.Scopes`, `.Preview`, `.Debug` (the pipe's helpers). The window is chamfered: clipped by a polygon window region instead of DWM's rounded corners, re-applied on `WM_SIZE`; the "Refined Steel" palette is in `App.xaml` (`#0a111b` surfaces, `#69bbe9` accent). `ActionRow` is one row of the action list (levels, filter, confirm, shortcut lookup) |
| `ResultRows.cs` | `ResultRows`: the result list's rows, bound once to `Results` and updated in place by `MainWindow.ShowRows` (search, folder browsing, Help): a slot with a new row object is a Replace, which keeps that slot's container and template tree; more or fewer rows are added or removed at the end; past 300 rows (a big folder) or when a row object moves to another slot, one Reset. Rows are matched by position, not id: the search builds new `ResultItem`s each keystroke (they carry the query's highlights). The update itself is `InPlaceRows<T>`, which the Ctrl+K action list (`MainWindow._actionRows`) uses too. `WhenPresentTemplateSelector`: a row part built only when the row has it (the profile badge) |
| `SteelControls.cs` | Drawn elements for the look: `ChamferBorder` (cut-corner frame, 1 device-pixel edge), `KeyHints` (`"↵ Open   Ctrl+K actions"` as keycaps; layouts and drawings cached, so a repeated footer costs a lookup), `TrackedText` (letter-spaced uppercase labels) |
| `HighlightedTextBlock.cs` | Renders matching characters as WPF runs and keeps Unicode text elements intact |
| `WindowRescue.cs` | Uncloaks windows a dead GlazeWM left hidden (see below) |
| `HiddenWindows.cs` | Windows their app hid (tray apps), which GlazeWM drops from its tree: `Observe` diffs consecutive snapshots (`GlazeClient.SnapshotRefreshed`, so no polling) and remembers a managed window that left the tree while it still exists, not visible (state `hidden`, empty id; at most 32); reset on a disconnect; `Current()` re-checks them through `IWindowStates` (`Win32WindowStates`: `IsWindow`, `IsWindowVisible`, show with `SW_SHOW` or `SW_RESTORE` if it was minimized). `Actions.ShowHiddenWindow` shows one, waits up to 1 s for GlazeWM's `window_managed` with its handle and focuses it by the new container id (else `ForceForeground`). Used by the app and window providers |
| `IndexClient.cs` | Client for GlazeIndex on `\\.\pipe\GlazeIndex` (`search<TAB>limit<TAB>text`, JSON reply); 150 ms connect timeout, a 3 s limit per request (10 s for settings requests), 15 s back-off when the service is down or doesn't answer; an unexpected reply reads as none |
| `WindowsRecent.cs` | Windows' Recent items: the newest `.lnk` files in the Recent folder resolved with `IShellLinkW` on a background thread, at most every 5 s; existing targets only (targets on the network aren't checked there: `Unchecked`, the provider checks them through `PathExistence`); `Changed` refreshes the home screen. `FileSearchProvider.Recents` shows them under "Recently opened" (`ProviderResult.HomeSection`) |
| `FolderBrowser.cs` | Folder browsing: the current folder and sort, the listing (`children`) and deeper matches (`search` with `in`) from GlazeIndex, fetched in the background with the newest request winning; builds the rows. `MainWindow` owns the keys and the chrome (`OpenFolder`, `BrowseUp`, `CloseBrowse`, `RenderBrowse`) |
| `FileSearchProvider.cs` | Files and folders from GlazeIndex: background query (only the newest in flight), cached reply, `Changed` → `MainWindow.RefreshResults`; recents for the home screen, whose existence comes from `PathExistence` (never a disk check on the UI thread); `ResultItem.FixedTitleMatches` carries the service's highlight; hits inside a shortcut folder are dropped while the shortcuts provider is on (`ShortcutRoots`, `IsInside`) |
| `Native.cs`, `Native.*.cs`, `Infrastructure.cs` | Win32 interop, each function declared once: `Native.cs` (windows, monitors, keyboard), `.Dwm` (`TryExtendedFrame`, `Cloaked`), `.Gdi` (`CreateDib32`), `.Process`, `.Shell`; the log (rolls over to `launcher.log.1` past 512 KB, also at start); `Background.Run` (work nobody awaits, its failure logged by name); the shared background STA worker, whose `urgent` work (Explorer tab select / new tab / the read at Enter) runs ahead of queued icon loads |
| `PathExistence.cs` | Whether paths exist, from a cache checked in the background (30 s fresh); a network path is checked on a thread of its own, so an unreachable server holds back nothing; `Changed` when something shows differently |
| `ProcessQos.cs` | `FullSpeed`: power throttling off and an inherited idle or below-normal priority class raised, once at the resident instance's start (EcoQoS otherwise slows it while hidden when GlazeWM started it); `Current` reads the state back for `ProcessQosTests` |
| `TypedPath.cs` | Typed path text worked out without touching the disk (`Resolve`: drive, UNC, `~`, `.\`/`..\`, `%VAR%`; the path, the folder to list and the typed name), `LooksLikePath`, `SplitScoped` (`~ words`, `%VAR% words`), `Expand` |
| `PathChildren.cs` | A folder's items for completing typed paths, from a cache filled in the background: GlazeIndex `children` for local folders, else a direct read (network on a thread of its own), at most 2000, 30 s fresh, 32 folders |
| `EnvironmentTable.cs` | Environment variables (process, then the registry's machine, session and user values; `Merge`), refreshed in the background on each open; `EnvSecrets` (the secret rule); `ShellFolders` (the well-known folders without a variable) |
| `PathSearchProvider.cs` | `PathRows` (a typed path's rows: the path, completions, "Looking…" / "Not found", a server row, the folder search; the browse filter's rows), `PathSearchProvider` (All and `?`), `EnvSearchProvider` (the `%` scope: name match, values only when no name matches, masked secrets) and `EnvActions` |

- **Matching a window to an app.** An app's IDs are its AppsFolder ID (an AUMID or a path), its exe name, its name with spaces removed, and for packaged apps the family name plus a small alias table (`PackagedProcessAliases`: Terminal, Notepad, Calculator, Paint, PowerShell → `pwsh`). A window's IDs are its process name, its process's packaged AUMID (`GetApplicationUserModelId`), and its window AUMID (`PKEY_AppUserModel_ID`). They match if the two sets share any ID. Squirrel apps (Discord) point at `Update.exe`, which is ignored; the name match covers them. When several apps share a window's IDs (many Start shortcuts start `powershell.exe` or `cmd.exe`: Developer PowerShell, Visual Studio's Debuggable Package Manager, the "… Command Prompt" tool shells), `AppMatcher` picks one: the app whose ID is the window's AUMID, then the one whose target is the window's exe path, a shortcut without arguments (`AppEntry.HasArguments`, from `System.Link.Arguments` at indexing) before one with, an exe-name match before a name or family match, and on a tie the first by name. Candidates come from an ID → apps index built once per app list. A classic console window already reports its shell (Windows answers `GetWindowThreadProcessId` with the console's client, so GlazeWM says `powershell`). A window of **Windows Terminal** (the default terminal on Windows 11, one process for all its windows) belongs to Terminal; it also counts for the shell in its active tab when the title names it (`TerminalShells`: an exe path, the console's first title, or "Windows PowerShell" / "Command Prompt" / "PowerShell", with or without "Administrator: "). A tab whose shell set another title counts only for Terminal. The app result's ● and a pending `@N` launch use this; window aliases use the primary app only.
- **Adding a provider.** Register it in `App.xaml.cs`. Search reads a cached snapshot and returns `ProviderResult` entries with a stable ID, match, optional hosting `WmWindow`, display fields, and an `Actions` function. That function is only called for the selected result (footer, Enter, a shortcut, the list), so a search allocates no actions; reuse `ActionKits` where it fits and `ActionKits.Single` for one action. The engine ranks results centrally and the UI renders the supplied icon, text and key hints. Providers with `IRefreshableSearchProvider` update their cache asynchronously when the launcher opens. The browser provider uses the hosting window for workspace ranking and `Actions.FocusWindow` before selecting the tab. The tab cache holds titles and runtime IDs in memory; the learned order counts a tab by its page (`RankKey`) with its browser and site as the group (`GroupKey`), while `UsageKey` stays one per browser.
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
  - `GlazeSupervisor.exe --ensure` (first argument; GlazeWM's Alt+Space binding, on every press) is a different, short
    job: it opens the launcher's mutex `Local\GlazeLauncher.Instance` and exits when that exists (no relaunch, mutex or
    log), else starts `GlazeLauncher.exe --detached --ensure` from its folder without inherited handles (which opens it)
    and logs `--ensure: the launcher wasn't running; started …`. It never becomes a supervisor;
  - `GlazeSupervisor.exe --open` (first argument; the Start menu shortcut setup makes, 2026-12-16) opens the launcher:
    running, it sends `show` over the pipe (after `AllowSetForegroundWindow` for the pipe's server, retrying for about 3 s
    while a starting launcher brings its pipe up); not running and no supervisor, it starts the supervisor with `--show`,
    whose first start (`--detached --supervised --show`) opens the launcher; not running while a supervisor waits (a
    restart delay, a dev build), it starts `--detached --ensure` as `--ensure` does, which the supervisor replaces later
    (exit code 3). It logs only when it starts something or fails;
  - a launcher started again after a crash gets `--restarted`, after a hang `--restarted=hung`
    (`launcher_args`; a replacement after exit code 3 keeps it): the launcher shows the tray notification "GlazeLauncher
    restarted" (`App.RestartNotice`). The first start and a Quit don't. Older launchers ignore the argument; with an
    older supervisor nothing is shown;
  - exit code 0 (Quit, or `--quit` before a deploy): the supervisor exits too;
  - exit code 3 (`App.ExitAnotherInstance`): its start found a launcher it didn't start running (GlazeWM's `--ensure`
    during a restart wait). The supervised start forwards nothing (no toggle); the supervisor asks that launcher to quit
    (ends it after 5 s) and starts a supervised one; three in a row and it waits 60 s;
  - any other exit (crash, killed): restart at once; repeats within 2 min wait 2 s, 10 s, then 60 s. After 10 crashes
    within 10 minutes (about 7 minutes of a launcher that crashes right after every start) it stops restarting, logs it,
    shows one "GlazeLauncher stopped" notice (which says to start it from the Start menu or restart GlazeWM, since a config
    reload doesn't) and exits; the shortcut (`--open`) then starts a new supervisor, and Alt+Space through GlazeWM's binding
    (`--ensure`) starts the launcher unsupervised until GlazeWM starts the supervisor again;
  - every 2 s, `IsHungAppWindow` on the launcher's main window, even while hidden (Windows' "not responding": no message processing
    for 5 s); three hung checks in a row end the process (exit code `0xDEAD`) and it restarts. A hang is caught about
    11 s after it starts.
  - A launcher already running when the supervisor starts is asked to quit over the pipe (ended after 5 s if it doesn't) and
    replaced by a supervised one. Only launchers started from the supervisor's own folder are replaced (matched by full
    path), and "quit" goes over the pipe only when its server is one of them (`GetNamedPipeServerProcessId`). A launcher
    from another folder (a dev build) is left running; the supervisor logs it and waits for it to exit before starting
    its own. A launcher whose path can't be read counts as its own.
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
  `--ensure` (for the GlazeWM keybinding, now through `GlazeSupervisor.exe --ensure`) starts and opens the launcher when it
  isn't running, and does nothing when it is.
- **Debug pipe commands** (send them with a `NamedPipeClientStream` to `GlazeLauncher` opened with `PipeDirection.Out`,
  since the server is in-only and `InOut` gets "access denied"; not available as exe flags): `query:<text>` types a query,
  `enter`, `enter:ctrl` or `enter:shift` runs what Enter would (nothing while hidden), `actions` opens the
  action list (Ctrl+K), `back` goes back a level, `key:<chord>` presses a key through the normal key handling (`key:ctrl+shift+3`,
  `key:ctrl+w`, `key:right`, `key:escape`; while the list is open, `query:` sets its filter), and `snapshot` renders the window to `%LOCALAPPDATA%\GlazeLauncher\snapshot.png` (the cut corners are transparent). `settings` opens the settings window,
  `settings:<page>` opens it on a page (a key such as `openwith`, `aliases` or `index`, or a title; other text is searched for, `settings:focus border`), and `snapshot:settings` renders it to `settings-snapshot.png`; `snapshot:preview` and `snapshot:image` render the preview beside the launcher and the large image view to `preview-snapshot.png` and `image-snapshot.png`.
  The pipe lower-cases every line, so a typed path arrives in lower case. The settings window is a normal window, so UI
  Automation from the agent's shell can press its buttons (`InvokePattern`), which is how Remove was tested.
  `ws:focus:N` and `ws:move:N` run the Alt+N and Alt+Shift+N actions (they use the current foreground window, so make
  sure the right window is in front). For crash-recovery tests: `debug:throw` raises an error on the UI thread, and `debug:crash` crashes a background thread
  (the launcher really ends; a replacement starts only after the first 60 s). `debug:hang` blocks the UI thread for 30 s,
  to test the supervisor's hang detection. `debug:busy:<ms>` holds the UI thread for that long (up to 10 s), and
  `debug:signal` is a GlazeWM binding-mode signal stamped as it arrives on the pipe thread (it isn't logged as a
  command): together they replay presses during a slow open through `SignalGate`. `debug:showtiming` logs the latest
  open's and close's step times. `debug:rescue:<hex handle>[,…]` runs the window rescue on those handles.
  Present mode: `present:on`, `present:off`, `present:pause`, `present:resume`, `present:clear`, `present:replay`, `present:preview`, `present:key:<chord>` (`present:key:alt+h`: the chord through the same
  matching as a real key, because synthetic keys are dropped) and `present:click:<x>,<y>` (a click ripple at a screen pixel).
  `installer\diagnostics\Smoke-Check.ps1` drives these commands against the running launcher and reads the rows back
  over UI Automation (the names screen readers hear); see [installer/README.md](../installer/README.md#smoke-check).
  A prefix leaves its scope chip on, so send `query:` then `key:back` before the next query (and `back` to leave an action list).
- **Rendering is software-only** (`RenderMode.SoftwareOnly`), and concurrent GC is off. GPU rendering loaded the NVIDIA driver into the process: about 113 → 77 MB private memory after a search. Working set is about 170 MB, mostly shared WPF DLL pages.
  Measured again on 2026-12-15 on the work PC (a fuller profile: learned order, more windows and tabs): about 140–150 MB
  private just after start and about 170 MB after 50 more searches (about 300 MB before the rows were reused, measured on
  a launcher that had run for hours).
  On 2026-12-16 (work PC, after the performance fixes below): about **100 MB** private just after start, **about 145 MB
  after 100 searches** and 150–170 MB after 150 or more, flat after that (no leak: handles and threads flat, and a forced full
  collection gives nothing back). What it is (`dotnet-gcdump`, `dotnet-counters`): only **10–22 MB of live .NET objects**;
  the .NET heap keeps **50–80 MB committed** (the workstation GC's young-generation budget, sized by the CPU cache, and a
  free hole of about 17 MB in the large object heap); the remaining **70–90 MB is native**: WPF's software rendering and
  glyph caches, the bounded bitmap caches (app icons up to 1,500 × 9 KB, site icons up to 2,000, tab pictures up to 8 MB),
  SQLite's page caches and the runtime itself. No cache is unbounded and none holds a clear surplus, so nothing was cut;
  a smaller young-generation budget would trade memory for more frequent collections while typing.
- **Result rows are reused** (2026-12-15, `ResultRows.cs`): the list is bound once and updated in place, so a keystroke
  rebinds the row containers it has instead of building every row's template again. The row tooltip (`Why`, the
  ranking explanation) is worked out when it opens, and the profile badge is built only on rows that have one. Near the
  top the list scrolls to offset 0 directly (`ScrollResultsToTop`) instead of `ScrollIntoView`, which forced a layout
  pass. On the work PC (pipe `query:` until the rows change over UI Automation, median of 5, about 13 ms per poll):
  `co` 109 → 39 ms, `outlook` 150 → 41, `cot` 143 → 40, `a` 128 → 45, `*base` 140 → 48, `?report` 145 → 61, `"` 133 → 84;
  typed `c`/`co`/`cop`/`copi` 107/86/174/122 → 44/20/31/23 ms. Launcher CPU per search (pipe only): about 124 → 52 ms.
  The search itself stays under a millisecond or two (`SearchPerfTests`); the rest is WPF layout and software rendering.
  The pipe's `query:` and `key:` commands aren't logged (scripts send hundreds).
- **Without GlazeWM** the launcher still starts and searches apps (noticed 2026-11-27, not designed for). What works and what should happen in that mode is in the backlog.
- **Search speed** (`SearchPerfTests`, Release build, 2026-12-07, on a busy work PC): over 5,000 favorites, 500 tabs, 300
  apps and 100 clipboard entries, a keystroke in All takes about **0.7 ms** (median; p95 about 7 ms, the one-letter
  keystrokes with thousands of matches) and **2 ms with `*`** (p95 about 16 ms). How: the query is split into words
  once per keystroke (`SearchTerms`, on `SearchContext.Terms`); `Fuzzy` matches case-insensitively on the text without
  copying it; subtitles skip the letter-by-letter tier in All (it would be hidden); the cross-field check builds its
  subtitle only for a loose query of several words; the engine keeps each section's best few instead of sorting every
  match; the workspace frecency lookup builds its key on the stack. The learned order (2026-12-09) adds no measurable time:
  in the Debug test build on the same busy PC the median was 2.3–2.5 ms with 600 learned pairs against 2.3–2.4 ms for the
  commit before it, because the pairs are scanned once per keystroke (`ForQuery`) and a result's key is hashed only when
  some pair relates to the typed text.
  **2026-12-16** (a scratch harness outside the repository, Release, every keystroke of the same queries, 30 warm-up passes,
  variants round-robin, baseline `e543d52` and the fixes alternated, medians of the runs; the PC was busy, so differences
  under about 20 % are noise): with 20,000 learned pairs a plain keystroke 1.7 → 1.0 ms; all features on (5,000 pairs,
  combine duplicates, recent windows, projects, files, demotion) 1.46 → 1.1 ms plain and 9.4 → 6.6 ms for one letter; combine
  duplicates on, one letter 8.0 → 5.0 ms, p95 82 → 21 ms. `ForQuery` at 20,000 pairs 0.34–0.41 → 0.06 ms, and with learning
  off 0.3 → 0 ms. A one-letter keystroke allocates 6.2 → 4.1 MB (the engine's own part 2.4 → 0.3 MB), and the gen1 / gen2
  collections during one-letter keystrokes went from 4–10 / 2–8 per 80 to 0–1 / 0–1, so the one-letter p95 (reference
  data) 17–24 → 7–9 ms. How: the pairs are indexed by their start (`UsageStore`'s `PairIndex`), at most 5,000; the clock is
  read once per search; the candidate lists are kept for the next search (they were new each time, about 2 MB on the
  large object heap); combining duplicates removes rows in one pass (it was quadratic); favorites build their subtitle parts
  once when read and a destination only when the search combines. Live (pipe to new rows, the user's settings) the times
  stay as on 2026-12-15 (`co` 40 ms, `outlook` 46, `cot` 51, `a` 41, `*base` 46, `?report` 62, `"` 44, typed `c`/`co`/`cop`/`copi`
  32/25/23/22 ms): those are WPF's, and the engine's part was already a millisecond or two.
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

**Check `clipboard.keepAfterRestart` before `--quit`.** When it's `false` in `%LOCALAPPDATA%\GlazeLauncher\settings.json`,
quitting or starting the launcher deletes the whole clipboard history and its images, pinned entries too. Tell the user
before you restart it, and either turn the setting on first (with their OK) or accept the loss with them. A copy of the
files alone doesn't help while it's off: the next start deletes the history again. With it on, back up `clipboard.db` and
`clipboard-images\` after the quit and before the new version starts, and delete that copy once the update has run fine
(it holds whatever was copied, unencrypted).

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
process is gone are deleted at start), so tests never write the real `launcher.log`, `usage.json`, `ranking.db` or
`settings.json`, and test runs from several checkouts at once don't delete each other's files. Tests run one at a time, because `WorkspaceGroups.LeftToRight`, `OpenWith.Shared`, `ExplorerFolders.Shared` and `Log.MaxBytes` are static. One test (`HotkeyTests`, the swap) registers real keys: Ctrl+Alt+Shift+F23 and F24, which no ordinary keyboard has, released at the end.

| File | Covers |
|---|---|
| `FuzzyTests.cs` | Match tiers (exact, prefix or whole word, word start, words in order, initials, substring, words in any order, subsequence), the user's examples (`tfs base`, `tfs repos`, `*base tfs`), camelCase and acronym word starts, words split between title and subtitle (loose only), score order within a tier, highlight positions (each word; ascending for loose matches) |
| `QueryAndScopeTests.cs` | `@N` parsing, the loose `*` (`*base tfs`, `* base tfs`, with `@N`; `*.zip` isn't loose), making a query loose (`Query.WithLoose`, after `@N`), the placeholders that mention `*`, the scope prefixes `.` `<` `^` `?` `>` `!` (and that `@`, `=`, `*` … aren't; plugins can't take `*`), which kinds each scope shows (favorites in All and `^`, shortcuts in All and `?`, keys in All and `!`) |
| `SearchPerfTests.cs` | Time per keystroke in All over 5,000 favorites (name, URL, folder), 500 tabs, 300 apps and 100 clipboard entries with some frecency and 600 learned text → result pairs, every keystroke of typical 1–3 word queries with and without `*`, with "How to…" offers off and on (roadmap S3); prints the median and p95 (see How it works › Search speed); a generous bound so a busy machine doesn't fail it |
| `ExplorerTabTests.cs` | Explorer tabs on in-memory tabs: `PathMatch` (ported from the older launcher), only GlazeWM-managed Explorer windows, tab strip names (folder name or full path), matching by name and by path, same-named tabs, home / scope / `@N`, loose matches only in a scope, network and `::` folders, actions and glance; in the engine: own section after Browser tabs, `^` and `<`, the switch (not refreshed when off, keeps the Tabs chip) and size 0; setting defaults and clamping |
| `ExplorerFolderTests.cs` | `folders.openIn`: where a folder opens (a tab showing it on any workspace, this one first; a new tab's window on this workspace, a shown one, then any; no folder window → new window), the folder and known-folder actions in both modes (no Shift variant in `window`; Shift+↵ Open in new window in `tab`, the other keys unchanged), the footer's Shift hint, the setting's default, normalization and unknown keys |
| `SmartRankingTests.cs` | The learned order with a fake clock: half-lives by kind (and the group's), the text weights and query key, credit by rank, picks for a text lifting it for that text and its neighbours, a better tier kept until the latch, the latch (3 picks, the strongest pair, fading), the cap of 30 inside a tier, Kp per kind, the group's half weight, tab keys, learning off (older boost, no text learned), pins (exact text, one per text, beat a latch, work with learning off), forget for a text and forget usage, reset, the why lines, Ctrl+K › Ranking, `TopHold` (≤ 3 points kept, a better tier or latch wins, hard after the arrows, in a scope and as the top hit), ties by usage; `ranking.db`: import of `usage.json` once (file untouched, faded rows dropped), a restart keeps pairs and pins; the pair index gives exactly what a scan of every pair gives (random pairs and texts, learning on and off, after pins, forgets and a reset); past 5,000 pairs the weakest go and pins stay, across a restart; save and close leave an empty `-wal`; the pick log (private kinds and scopes never logged, hashed keys, query length, the previous pick, 90 days and 50,000 rows); `TypingTrace`; the report's metrics |
| `RankingTests.cs` | `SearchEngine`: tier, then title before subtitle, then open windows (other workspace, then this one), then score (match + provider priority + usage boost), usage, title, ID; top hit and section order and sizes, "Show all" rows; loose matches flooding one section don't bury another's strong match, `*` adds 2 rows (not to a size-0 section); the "Try *…" suggestion's threshold (0–2 weak results for 2+ words, not 3, not a words-in-order match, not one word, not loose), always last; one-scope lists (400 cap, empty query lists all); home screen (Recent 6, provider sections 4, Open windows 40); pinned rows; highlights; alias vs name of the same tier; Top matches: the Copilot tab and desktop app while typing `co`…`copilot` in the spec's three cases, pasted text, a refresh, a pin, the same leading word only, the section's total (R7) |
| `ProviderTests.cs` | The command list, the go-to-workspace row, the app provider (an app named after the typed exe wins, open-window badge; a console window goes to the plain shortcut of its exe, not Developer PowerShell or a tool shell; a Terminal window counts for Terminal and the shell its title names; terminal titles), windows by title or process, known folders, a browser tab row (tab glyph, browser as the badge) |
| `ProcessTests.cs` | The Processes provider with a fake `IProcessSystem` (nothing real ended): the record parser (names in the same buffer, a damaged list), CPU against the baseline, only a sample with details since the open shown; mine only vs `showAllUsers` (another user's row can't end), a program row (count, summed memory, End all with Ctrl+Delete) and a typed PID, CPU-then-memory order, never on All's home or with `@N`; Enter switches to the window or opens the actions; protected and Explorer rows; End process tree (children first, an older process with a reused parent ID left alone), a refusal on the row; Ctrl+Delete arms End and the second Enter runs End, kept through a refresh; the `&` prefix and defaults. Against the real system: this process is listed as mine with its exe, and a started `cmd.exe` isn't ended for a wrong start time but is for the right one |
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
| `WindowPreviewTests.cs` | The window preview: which window each result previews (a window; a browser tab in front or in the background with its note; a running app's window Enter focuses with "1 of 2", a single-window app, an app not running; plugin items resolved or by `hwnd`, a plugin item with a picture (its window meanwhile, the live window alone when in front, only the picture without a window), pictures equal until a new `capturedAt`, the caption's age; folders and commands none); placement (right at the set width, top-aligned; narrower on a 150 % screen; left; below, centred; nothing fits; a forced side never moves; a tall window keeping its shape on a short screen; unknown size; a second monitor); the follow delays (first, swap, hide, same window); `preview` settings defaults and cleaning; an app's windows in a fixed ring (three workspaces, shuffled order, two on one workspace, names that aren't numbers, nothing focused) with the preview naming the same window (R4) |
| `SelectionTests.cs` | Enter runs the row shown: a title starting with the query beats an open window elsewhere on a tie (the `app-notes` / `my-app-notes` case, also as top hit), without a prefix match the old order, a better tier still wins; the selection hold (new query, moved row, first row within and after 300 ms); a deactivation while still in front doesn't hide, nor does the launcher's own preview or image view in front; `SelectionTracker` with rows built by the engine: an automatic "Try *…" row gives way to late results at any time, a moved-to row stays, no hint in Files or for file filters (R1) |
| `ResultRowsTests.cs` | The result rows updated in place: the same row objects raise nothing, new ones replace their slots, more or fewer rows are added or removed at the end, a moved row object or a long list is one Reset, rows found by id and by object; a real `ListBox` (off-screen window, recycling) keeps the same containers through a new search, with the new rows' screen-reader names and the selection set afterwards; the row tooltip worked out on opening for the row's current result; a part built only while the row has it |
| `AccessibilityTests.cs` | What screen readers get: key hints, badges, rows and action rows in words; announcements (a new list's count, then moves only, silent on a refresh); settings fields and check boxes named from their text (beside, tooltip, above but not an empty note; panel rows by their first line), status lines live; `KeyHints` and `TrackedText` as text |
| `ChipScrollTests.cs` | The chip row's scrolling: a row that fits stays at 0, a chip in view doesn't move it, chips past either edge come in with the fade margin, the first and last chips go to the ends, a chip wider than the room shows its start, hints only on a hidden side, wheel steps clamped |
| `ActionTests.cs` | Action lists of apps, windows, files and folders and their shortcuts: Ctrl+Enter, Ctrl+1–9 and Ctrl+0 = workspace N (+Shift stay), Ctrl+Shift+Enter, Ctrl+W, End task only from the list, `KeyChord`; Ctrl+J / N / P / U (`NavigationKeys.Step`: Ctrl alone, off = nothing), no action using them, `navigation.emacsKeys` default and unknown keys; the Ctrl+K filter (`ActionFilter`): word starts and initials only by default, best first then list order, a submenu row by a later word, looser matches only when nothing else matches, the switch off as before; only an action that worked counts: a throw, a cancel, a declined prompt or a gone target adds no score, pair or pick-log row; a waited-for action only through `Commit` (R6) |
| `KeysTipTests.cs` | The first-run tip: on top of All's home screen but not the first selection (`ResultItem.FirstSelectable`), Enter opens Keys, not with text, `@N` or in a scope, the setting off and on again, Hide this tip |
| `OpenWithTests.cs` | Choose an app…: `ExeRank` (Program Files, the user's programs, Windows and System32 themselves first; WinSxS and other copies later), copies of one program grouped under the best-placed one with "N more copies", copies of an app's program under the app, the row limit; the solution IDEs for `.sln` / `.slnx` (Visual Studio, Rider, VS Code in that order, one row per program, VS Code with the folder, none for other files) |
| `WebSearchTests.cs` | `??`: the pinned row with the words as typed and its address, only after two `?` (not in All, not with `@N`), the empty row inert, the switch off; URL encoding, the user's address, unusable addresses falling back to Bing, an empty setting; the home footer's `?? web` |
| `FocusHistoryTests.cs` | Recent windows (W2) replayed with a fake clock and fake processes: most recent first without the current window, a hop under a second, a repeat and the launcher's own window never count, two same-title windows stay two, ten at most, a closed window, a reused handle (another process or GlazeWM id) and an empty workspace, Clear, off and privacy (unknown: kept, not listed; private: not remembered); `<` with nothing typed starts with the section, typing and All unchanged, Enter on a closed one fails with its message, the command only while on. Exact items (W4): a tab switch in one window is a visit, an exact tab replaces its window's plain entry, the tab in front isn't listed but the window's other tab is, another profile or connection is another item, an item named just before its window's focus joins it (not after 300 ms, not another process's), items off ignored and forgotten, a gone item leaves its window |
| `ReviewLinkTests.cs` | Review links (W6): the settings box's lines (valid, no `=>`, no scheme, a relative folder, credentials, once each), address matching (whole segments, any case, scheme, port, host, a prefix without a slash) and folder relations (equal, inside either way, `repo` vs `repo2`, another drive) |
| `ProjectTests.cs` | Projects (W7) with a fake desktop and opener: the store's round trip, a rename keeping the id, limits, duplicates and bad members dropped, a corrupt file moved aside, a newer file never written; refused pages (not http(s), credentials, token keys in query or fragment); the checklist unchecked, Enter toggling, refused rows with reasons, Save checked storing only the checked rows, names empty or taken; Ctrl+Enter kept with consistent shortcuts and not reached from the `#` list; the dry run's states (open, missing, unavailable, unknown, several); Open missing opening only the missing ones and a second run none; a failure named and not counted as a use, a success counted; off: nothing listed; the stable usage key, Pin to Home and aliases |
| `DestinationTests.cs` | Combine duplicates (W5): page keys (scheme and host case aside; query order, fragment, port, path case, profile and browser kept apart; other schemes, credentials, an unknown profile refused) and file keys; off both rows; on one row in either order, its Enter, the other's actions said whose and counted for it; two tabs, two favorites, another profile, an alias and a scope leave the rows alone; a selection and a held top on the favorite stay when its tab arrives; 10,000 rows paired in one pass; the one-pass combine leaves the same rows as the older remove-per-row loop (random rows) |
| `FrontWindowTests.cs` | The window in front: which windows count (desktop, taskbar, the launcher itself, gone), the Explorer read arriving later and a later capture winning, a slow read not holding the capture (its row follows through `Resolved`) and a late read of an earlier capture dropped; its actions with a fake GlazeWM (the commands by `--id`: move, `toggle-floating --centered`, `toggle-fullscreen`, `set-minimized`, `set-floating --shown-on-top=true/false` and `shownOnTop` parsed from the tree), an unmanaged window and GlazeWM offline, Move to monitor ›, Explorer selection and folder rows (one program, VS Code found or not, This PC, a share, a selection over the cap); the `@N` row (already there, with text, switched off), the home row (off by default, pinned, `OpensActions`, All only), `#` refused to plugins and in the home footer; Alt+Shift+N with a given window |
| `WindowElevationTests.cs` | Open another / Restart as administrator with the Win32 side faked (no UAC, nothing started or closed): which windows get the rows (elevated, own, explorer, UWP, unreadable, unknown elevation, packaged desktop app through AppsFolder, no visible window), the confirm text and window count, the switch off leaving the list as before, Ctrl+Shift+Enter unchanged, the subtitle cache; Open another's start and a declined or failed prompt; Restart's helper request (process and children, arguments, timeout), a declined prompt closing nothing, the notifications; the helper's order (close, wait for all, start), an app that doesn't close or a lingering child (no relaunch), an app already gone, a failed start and a bad request; the request round trip; cutting the program off a command line |
| `FocusBorderTests.cs` | The focus border: the ring and its hole, cut at the monitor edge, negative coordinates, none for fullscreen, maximized or empty windows; the width at 100/125/150 %; the four strips and their sources, a strip off the monitor hidden, the radius capped at half the window; painting: square corners solid, rounded corners empty outside the curve, opaque on the edge, empty in the hole, partly covered on the curve (anti-aliased) and mirrored left to right, a see-through colour premultiplied; the radius at 150 %; `auto` on only before build 22000; colours as ARGB both ways (`#rrggbb`, `#rrggbbaa`) and the settings → GlazeWM → default order; the settings defaults and hand-edit cleanup; the handle from GlazeWM's `focus_changed` event; GlazeWM's border colour from its config (missing key, broken YAML, missing file) |
| `TrayIconTests.cs` | The tray icon's drawing: a PNG of the requested size (16, 20, 24, 32 px) with transparent cut corners and an opaque middle, and Windows accepting it as an icon |
| `PresentModeTests.cs` | Global matching, mode handling, privacy markers, safe actions, line limits, repeated outcomes, display choice and input filtering. |
| `HotkeyTests.cs` | Hotkey text: canonical form, what's refused (no modifier, Shift only, workspace keys), `RegisterHotKey` flags; the default registers as Alt+Space always did; the Keys hotkey off by default (nothing registered), the two keys can't be the same, Clear only for the optional key (and it empties an unusable value), the specs' settings; a hand edit swapping the two keys (the one test that registers real keys, Ctrl+Alt+Shift+F23/F24), and still no duplicate |
| `SearchOptionsTests.cs` | The General and Search settings: defaults, clamping, unknown nested keys; the engine with a default settings file equals no settings; providers off (not searched, not refreshed), size 0, custom sizes and home limits, `openWindowsFirst` off, which scope chips stay, the home footer legend; each provider's refresh reported alone (a slow or failing one holds back nothing); every switch and section size has its own table row, every size clamped; the section order (cleaned on load, the default not written, missing sections back in their default place, new plugin searches last, a saved order moving built-in and plugin sections but not the top hit) |
| `SettingsTests.cs` | Defaults, defaults written when missing, comments and nulls, `workspaceOrder`, unknown keys kept, broken JSON, Open with rule cleanup and `NormalizeExtension`; a save that fails changes nothing (and is retried first), `Changed` always carries the current settings in order |
| `PathAndEnvTests.cs` | Typed paths (`TypedPath.Resolve` for drives, `/`, `~`, `%VAR%`, `.\` from a base or the profile, `..\`, UNC, a lone `%`; servers and shares never listed; non-paths, unknown and secret variables; `SplitScoped`); the secret rule (secrets and ordinary names); the table (`Merge`: registry over process, `Path` joined, sources; `ValueForPath` refuses secrets; the well-known folders on this PC); the `%` scope (`%user`, `%appd`, `%temp`, `%prog`, a closing `%` on top with its highlight, a secret masked, never matched by value or expanded, its copy confirmed and its value in no action; folder and text values' actions; listing, value and folder matches; kept out of All at size 0); typed paths in the engine (completion order and highlights, a trailing `\` and hidden items, an existing path as the top hit in All, "Not found", the switch and scopes, a network folder listed off the caller's thread with → completing, a server row read from nothing, relative paths from Explorer and from the browsed folder, `appdata%\Co` in `%`) |
| `CalculatorTests.cs` | The calculator: a table of about 100 expressions (precedence, `^` right to left, unary minus, `%` as remainder and percent, `of`, implicit multiplication, separators inside and outside function arguments, `_`, scientific notation, hex and binary, functions, degrees, exact decimals, the double fallback for big and tiny numbers); about 40 errors as messages (division by zero, incomplete, missing operator, unknown name, bad separators, too big, not real, `ans` unset, bad targets, argument counts) and the length and nesting limits; conversions (hex, bin, dec, byte units, auto unit) with title and copy text; grouping, hex and binary forms; the normalized subtitle; `ans`; what counts as math and the All pre-check (dates, paths, words); no allocations while typing; the provider (the row and subtitle, the inert error row, pinned in All only for math, no pinned row for about 30 ordinary names with digits and operators such as `7-zip`, `notepad++`, `win-x64`, `ffmpeg-6.1`, `report_2024-q3`, Enter / Ctrl+Enter / copy expression, hex and binary, `ans` and the empty `=`); the engine (no "Try *…" row, size 0, switch off hides the chip) |
| `SettingsPageTests.cs` | Windows Settings pages with a fake system and opener (nothing real opens): the table's shape (ids, page names, lower-case keywords, rename order, every category named and with a glyph); on the real PC, every page the table offers for its build is one the Settings app knows (skipped when the names can't be read); builds 17763, 22631 and 26100 (pages added, removed, renamed; categories that moved); old names find renamed pages; battery pages; unknown pages, missing tool files and no `ms-settings` handler; the binary scan and its sanity check; `showonly:` / `hide:`, DisallowCpl, RestrictCpl, NoControlPanel (no chip); policies re-read on open, the environment once; keywords (wifi, resolution, dark, path, bluetooth, mic, hidden files, time zone) with the subtitle highlight; main page before the privacy one; All without loose matches and Start-menu tools, `@N`, home recents, an empty `$`; the engine (switch default on, 3 rows, `$`, size 0, switch off hides the chip; an app of the same name first); Enter, elevation, Ctrl+Shift+Enter, Copy link / command, `mmc.exe` for an elevated console; alias names |
| `GlazeSignalTests.cs` | Opening through GlazeWM: recorded `binding_modes_changed` messages through `GlazeClient.Dispatch` (mode on, off, another mode, other events, not JSON), `glazeSignalMode` (default, trim, empty = off, case), `--ensure` and `--keys` parsing and what a second start forwards; a supervised start that finds another launcher forwards nothing and exits with 3; `SignalGate` with the logged signal sequences (a double signal, a held key, a burst stay open; a deliberate second press closes; a doubled close doesn't reopen, nor does a key held while closing; the repeat delay per `KeyboardDelay`; the 2026-12-14 slow opens: presses during or just after a 2.2 s open and six queued during a 907 ms one leave it open, a deliberate press after it was visible closes it, a press during a close doesn't reopen); the `slow show:` line (`ShowTiming.Describe`) |
| `FeatureCatalogTests.cs` | The feature catalog: unique dotted ids, complete entries, every key, setting control, scope and action id it names exists, every scope prefix and typed syntax has a feature, unavailable features say why, plugin scopes join from their chip only |
| `FeatureBenchmarkTests.cs`, `FeatureBenchmark.cs` | The feature-search benchmark (roadmap S1, below): the fixture's shape and strict parser, Help's ranking per split and topic, no help offer on ordinary searches in All, matching time |
| `FeatureMatcherTests.cs` | The everyday-words matcher (roadmap S2): phrases, reordered words, inflections, punctuation, case, duplicates, numerals, mixed scripts, unknown words, smart quotes; monitor vs workspace, desktop only with a move or go; the opposite direction's penalty; ambiguous single words; negation flagged; literal shortcuts and the exact title at 100; the score's parts and the words it matched; what's selected (+5); the caps; typos only in long words and only when asked; stems; Help's order; a plugin connecting; no holdout question written into the catalog |
| `FeatureOfferTests.cs` | "How to…" in All (roadmap S3): one row at the end for a clear task phrase (also with smart quotes and a misspelling), none for ordinary searches, a document titled "Move Window", a Windows settings page, `??`, `#3`, `@3`, `*`, paths, URLs, math, filters, negation or both directions; off by default (rows as before, "Try *…" back); never with "Try *…"; an alias wins; every provider off; a late file withdrawing it and taking the selection; a weak late result taking the selection; the eligibility rules; the row says why; never counted or learned |
| `JourneyTests.cs` | The whole journey (roadmap S4): rows, the row Enter is on and what running it did, each failure named apart (missing candidate, wrong rank, wrong selection, failed action); a short app query, an alias, a file arriving late, a late file replacing only a hint, a plugin timing out; `#` and `!` in All; Help with a paraphrase and a misspelling only preparing, a feature that's off, no window in front, a plugin gone |
| `KeyCatalogTests.cs` | The cheat sheet, on synthetic `config.yaml` files in a temp folder. Ported from the older launcher's `ShortcutCatalogTests`: titles, keys and groups from comments, a group ending at a blank line, "… and follow", binding modes with their own source, `Describe`, `KeyLabel`. New: launcher-driving bindings and modes left out (by name and by `glazeSignalMode`), block lists and YAML anchors, `GLAZEWM_CONFIG_PATH`, the cache (parses only on a change, never writes), missing and invalid files, launcher keys from the settings (custom hotkey, Keys hotkey, emacs keys off), every scope prefix listed; the provider in the engine: list order for an empty `!`, search by title / keys / command / group with subtitle highlights, keyword-only by default and a "Keys" section when sized, `@N`, the pinned error row, Run sends the exact strings in order (a quoted `shell-exec` untouched) and stops at a refusal, Copy actions, inert launcher rows and no Ctrl+digit, settings defaults and clamping, the switch hiding the chip |
| `KeyboardLayoutTests.cs` | English layouts by language ID, the first installed English layout, the restore rule (nothing switched, changed by the user, per-window mode, restore), `switchToEnglish` default and saving |
| `BackgroundWorkTests.cs` | Nothing waits on a disk or server on the UI thread: `PathExistence` (unknown until checked in the background, a hanging server holds back neither the caller nor other paths, stale answers checked again), the home screen's recent files and Windows' recent items on the network, the icon cache (network paths never loaded, least recently used evicted at 1500, a miss retried after a minute), urgent shell-worker work ahead of queued icons |
| `IndexClientTests.cs` | The GlazeIndex client against a fake service on a pipe of its own: a service that never answers gives up after the request timeout, an unexpected reply is null (not an exception), a normal reply; the file provider sends `*base tfs` without the `*` (and asks one row more), `*.zip base` as typed, marks every query word in a file's name, and ranks a hit whose words aren't in the typed order along its path as "any order"; with a fake search, clock and timer: the file provider re-renders on empty and failed answers, interim rows follow GlazeIndex's rule, a new open or going short asks again, indexing and unreachable answers are re-asked once, sorted hits keep GlazeIndex's order in Files and All (R2, R3); words found only in a folder are marked in the subtitle as GlazeIndex matched them (every place in the folders, not the drive, not words in the name, filters or the loose `*`; path fragments) |
| `GlazeClientTests.cs` | GlazeWM's tree read tolerantly (missing fields get defaults, a nameless workspace or a window without an id is skipped, monitors always kept), a reply without monitors is an error, a reply GlazeWM never sent doesn't shift later replies |
| `HiddenWindowTests.cs` | Windows their app hid (fake `IWindowStates`): remembered when a managed window leaves the tree hidden, forgotten when back in the tree, shown, closed or after a disconnect; window results (`hidden` badge, Show window, no preview, not on the home screen, listed by `<`) and the `ws N · minimized` badge; an app with only a hidden window (`● hidden`, Show window first, an open window still wins); Show window focusing the new container id after `window_managed`, and doing nothing for a closed window |
| `WorkspaceSyncTests.cs` | With a fake GlazeWM (`GlazeClient.SendOverride`): a reload that isn't answered keeps the new config and is sent again, a refused one puts the old config back, `GLAZEWM_CONFIG_PATH` is the file written, Ctrl+Alt+R syncs when Windows counts other monitors |
| `WorkspaceMonitorChangeTests.cs` | A second or third monitor connecting on any side, against a fake that follows GlazeWM 3.10.1's monitor and workspace rules (and fails as it does with all groups on one index); repairing a monitor without a workspace; cleaning up after the error |
| `WorkspaceBindingsTests.cs` | `WorkspaceBindings.Apply` on synthetic configs: the generated anchors (aliases untouched); a hand-made flow-style config (comments, a commented-out entry, `'…'` and `"…"` names, extra keys) and block entries (CRLF, unquoted names, trailing comments, `#` inside quotes, key order, non-group names) set by group with nothing else changed; anchors on entries with same-group aliases; an alias across groups refused; nothing to set (GlazeWM's default config, no `bind_to_monitor`, no `workspaces`, a one-line list) is a problem that says what to do; `CommentStart`. `WriteBindings`: one backup per file, then reloads only on a change; a problem logged once and nothing written |
| `HousekeepingTests.cs` | The log rolling over past its size limit (faded usage scores: `SmartRankingTests`) |
| `WindowsActionTests.cs` | The Windows actions with a fake `IWindowsSession` (nothing real ever runs): matching by name and other words with the subtitle highlight, `@N`, home recents, loose matches only in `>`, sleep and hibernate only when offered (refreshed on open), which actions need a second Enter, Run calls the session and saves frecency before shut down / restart / sign out, the Recycle Bin row (contents, inert when empty), the switch (on by default; off = in no scope, no chip on its own), alias names. `ResultConfirmation`: arm then run, another row or a plain action or a cancel disarms, `Carry` keeps the same result through late results; Open Recycle Bin (its contents, `trash`, before Empty for "recycle bin"), UEFI firmware settings (only with UEFI, `bios`, a second Enter, usage saved first), Lock and turn off screen (focus back, at once) |
| `ClipboardHistoryTests.cs` | Clipboard history with a fake clipboard and keyboard (nothing real is read, written or typed; synthetic text and images; a real SQLite database in a temp folder): the same content to the top keeping its source; private / blank / too-long text and excluded apps never kept; long text kept whole, its start in memory; optional count and age limits sparing pinned entries; settings defaults, clamping and the older keys dropped; switch off deletes the database and images; kept across a restart, or deleted at quit and start; the older `clipboard.dat` imported once (broken: skipped) and deleted; the size cap removes the oldest unpinned entries and their image files; clearing a range or all keeps pinned ones; older entries and deep matches found through the index (not under 3 letters, strict word order, `*`), arriving through `Changed`; images stored as PNG with a thumbnail, the same picture as a DIB deduplicated, found by word, size, program and date; images and files off, a huge or broken image skipped; copied files listed and pasted as files; matching, titles, subtitles and age; the engine (pinned then newest, Pinned badge, not in All at size 0, a section at size 1, the chip); Paste, Copy only (long text and images read from disk; a missing image file forgets the entry), nothing typed when the window is gone; Pin, Ctrl+Delete; the three clears need a second Enter (inert when empty, no usage from an entry's list); rich text: HTML and RTF stored compressed and counted, pasted with the text, the Rich badge, a plain copy of the same text dropping them and a rich one bringing them back, wrapper-only HTML / an oversize format / an excluded app / `richText` off keeping text only, deletes and clears removing them, a version 1 database upgraded with its rows, the wrapper check, CF_HTML offsets and compression; the preview: rows' content previews (equal for the same entry, the timing), long text's first 200 lines read past the cached start with the footer, a long line's character footer, code detection, image / files / RTF / HTML-only previews and a missing image file, the shape; paste as plain text: Ctrl+Shift+Enter and its copy put only the text, plain entries get no extra actions, `pastePlainByDefault` swapping Enter and Ctrl+Shift+Enter; `preview.wrap` (default, the shape with it off); Copy / Paste selection only while that entry's preview has a selection (Ctrl+C on it, kept under `actions.consistent`); an image's View large on Ctrl+Enter (kept under `actions.consistent`, the full image loaded), none on text |
| `RecentSearchTests.cs` | Recent searches: the same search again moves to the top (case, spacing; another scope is another), the newest kept, delete and clear, kept across a restart in its own file; what's recorded (the box text and scope) and what isn't (off, Private view, no pick, an empty or `@N`-only box, Clipboard / Env / `;` scopes, `NoHistory`, a private kind); the scope newest first, matching the text or the opened result, not in All or on the home screen until given rows, the home header; the switch hiding the chip and the clear command; the actions (Search again with its scope, Open again, a gone plugin scope falling back to All, Remove, Clear needing a second Enter); scope tokens |
| `PreviewTextTests.cs` | The clipboard preview's text: lines with their own breaks and a selection across them copying the exact characters, word and line at a point, highlight ranges by the clipboard search's rules (phrase, else each word, the cap), runs across a line and merged overlaps; the image view's zoom: fit (shrink only, DPI-aware actual size, percent), zoom around a point, pan bounded at the edges, centring, the scale limits |
| `ClipboardPerfTests.cs` | Startup, adding and every keystroke (the in-memory part and the index part) with 10,000 texts and 200 images, or 100,000 and 2,000 with `GLAZE_CLIPBOARD_BENCH=full`; prints p50 / p95 and the slowest index searches (see How it works, Clipboard history speed); generous bounds |
| `PluginTests.cs` | Plugins with a fake plugin on a real pipe of its own (`FakePlugin`): declaration parsing and its warnings, refused declarations, items checked one by one (device paths, URL schemes, lengths, the limit), allowed shortcuts; the connection (CRLF, BOM, 10 bad lines, an over-size line, a request timing out and cancelling); the host (connect, push, search like any provider, its chip, prefix and section, own scope in the plugin's order, disconnect removes it all; keywords and no loose matches in All; instances merged with their names, shared searches once; actions: default first, the plugin's shortcut over a built-in's, `actions` narrowing; invoke success with its params, errors with the plugin's message, a gone item hidden, no answer = go on after 1.5 s; query mode answered late, in the plugin's order, "Show more", too short for All, a loose query sent without the `*` and with `loose`, the text sent as typed with its case; switched off and on; prefix conflicts and the user's override; misbehaving plugins disconnected; bursts of lists applied at most every 100 ms); manifests; and the sample stdio plugin in `docs/plugins/projects` run from its manifest through PowerShell 7 (skipped without `pwsh.exe`). Previews and superseding: `supersedes` needs `plugin.pid` and only names `browserTabs`; the `preview` hint; `preview` replies (JPEG and PNG, no picture, another type, bad base64, bytes that aren't the type, too large); `PreviewAsync` asks the instance with the item's id, data, width and visibility, and is cancelled with `$/cancelRequest`; superseding lasts while the plugin is connected and switched on; malformed messages: a truncated line (one bad line) and a frame cut off by the end (dropped), a whole line over the limit arriving at once, an id or method of the wrong type (Invalid Request, never a notification), error replies that are a string or have a non-number code, a reply twice or to nothing, a string `protocolVersion`, `initialize` twice, wrong-typed `results/set` params and items, and one bad item (a non-number highlight, a duplicate id, a non-string title) dropping only itself; a saved page alias finds the extension's tab after it connects, without a second "not open" row, and falls back without an address (R5); capabilities (W3): agreed only with a plugin that asks, at the lower version, unknown ones left out; `item/activated` once per listed item in sequence order, waiting once for a list that comes later, never stale, private, of another profile, malformed or of an unknown version, cut at 20 a second, none after a disconnect; `outcome` closed and refused fail the action only with `focusAck`; identity keys only with the capability and never for a private item; project folders from `initialize` and `project/set`; an editor tab's file as an open destination |
| `BrowserHostTests.cs` | The browser host's own copy: nothing copied while the host isn't registered, a manifest naming the launcher (an older build) moved to the copy, one naming another host left alone, no host next to the launcher leaves the manifest, a running copy (a mapped native DLL stands in) moved aside and deleted once free, the old `chrome-extension://` launch recognised. The relay itself is tested in `browser-host/` (`cargo test`). |

Write new tests against the launcher's types, with `TestData` (snapshots, windows, a settings file in a temp folder) and
`FakeProvider`. A feature that changes pinned behaviour on purpose updates the test in the same commit.

### Feature-search benchmark (roadmap S1)

`dotnet test launcher.Tests -c Release --filter Category=Benchmark --logger "console;verbosity=detailed"` prints the tables
(also written to `feature-benchmark.md` next to the test binaries). The questions are `launcher.Tests\Fixtures\
feature-queries.tsv`: the roadmap's synthetic `queries.tsv`, kept verbatim (fixture version = its git blob `7b03bb7`):
36 features × 5 `dev` phrasings + 1 `holdout` phrasing, and 24 `all-negative` ordinary searches. The parser is strict
(header, three columns, known split, a topic per question, no duplicates). Four fixture ids name a catalog feature
differently; `FeatureQuestions.Labels` maps them, each with its reason. Scores: the expected feature first, in the first
three, MRR and missing, per split and topic, with the worst confusions; Help is scored with every feature available and
nothing selected. All is checked with realistic ordinary results (apps, windows, files, Windows settings pages, commands,
the calculator, web search, typed paths) for help offers where none belong. The `holdout` lines are never used to write
vocabulary. Only ids are reported, never search text from a real machine.

| Build | Scorer | dev first / top 3 (of 180) | holdout first / top 3 (of 36) | MRR dev / holdout | offers on 44 ordinary searches |
|---|---|---|---|---|---|
| `c87329b` (baseline) | D4 word search (Help as shipped) | 34 / 34 | 0 / 0 | 0.189 / 0.000 | — (no offers) |
| `7871687` (+ `file.partial`, app location) | D4 word search (Help as shipped) | 35 / 35 | 0 / 0 | 0.194 / 0.000 | — (no offers) |
| `8bdd351` S2, first build (vocabulary from the dev split and the feature titles; holdout untuned) | S2 matcher | 175 / 179 | 21 / 24 | 0.982 / 0.669 | — |
| `8bdd351` S2, after fixing dev-split misses (holdout not used for tuning) | S2 matcher (Help as shown, typos on) | 180 / 180 | 22 / 25 | 1.000 / 0.696 | — |
| `1e3e718` / `fc350b4` S3, `search.featureSuggestions` on | "How to…" offer in All | offered 131 of 180, all right | offered 8 of 36, 7 right | — | 0 |
| after the live check (naming a monitor or a workspace counts against the other) | Help as shown / offer in All | 180 / 180; offered 132 of 180, all right | 22 / 25; offered 8 of 36, 7 right | 1.000 / 0.696 | 0 |

Timing (Release, warmed, one PC). Baseline: D4 word search 0.036 ms median per question over 46 features (0.21 ms with
546); `SearchPerfTests` plain median 1.02 / 1.20 / 1.26 ms, p95 8.3–9.2 ms (three runs). Final: the S2 matcher with typos
0.056 ms median, 0.09 ms p95 over 48 features (0.17 / 0.70 ms over 548); a new catalog after a plugin connects, built and
matched once, 0.02 ms; Help's rows 0.08 ms. `SearchPerfTests` paired, offers off then on, three runs: plain median
0.85 / 1.39 / 1.30 ms off and 0.62 / 0.63 / 0.63 ms on, p95 9.5–11.5 ms off and 6.4–8.7 ms on. The "on" run is the
second (warmer) run of each pair, so it looks faster; there is no measurable cost.

**S4 decision (2026-12-12).** Help reads everyday questions well enough to ship as is: every dev phrasing first, 25 of
36 unseen holdout phrasings in the first three (from 0). The release gate for automatic offers is 33/36 holdout in the
first three, no ordinary-search intrusion and no unrequested action: intrusions and actions are 0, but 25/36 misses the
gate, so `search.featureSuggestions` stays **off** by default. With it on, an offer is rare and nearly always right (dev
131/131, holdout 7/8; the wrong one read "get … on my left screen" as Bring here instead of Move to another monitor).
The 11 holdout questions not in the first three, by what they need (none needs a missing provider):
- **Vocabulary** (10): a running app as "already running" (`window.switch`), "saved web pages" (`tab.favorite`), "default
  search engine" (`web.search`), file-type families such as "spreadsheets" (`file.extension`), "half the filename"
  (`file.partial`), "look inside … without opening Explorer" (`file.browse`), "most recent … at the top" (`file.sort`),
  "complete address … as text" (`file.copy`), "type fewer letters" (`search.alias`, close to needing meaning rather
  than words) and "remind me when ten minutes are up" (`bar.timer`).
- **A new route** (1): "which key combination moves the focused window" is a question about a feature's key; it would be
  best answered by the Keys list filtered to that action (`keys.find` with the matched feature's words), not a feature.
Growing the vocabulary needs new labeled dev phrasings (never the holdout lines), the human trial (D5) and the user's
own words (P4); a meaning-based matcher is X1. The Check by hand list in the backlog has the live checks.

## Known issues

Recent searches (2026-12-23) are checked through the pipe only (backlog, Check by hand). Open again finds the result by
its ID: a window's or tab's ID changes when it's reopened, so then only the search shows (Enter runs it by hand). A
search recorded in a plugin's scope comes back in All once that plugin is gone. The history isn't encrypted (like
`clipboard.db`, only this account can read it).

Processes (`&`, 2026-12-23) are checked through the pipe only (backlog, Check by hand). Without administrator rights an
elevated process, another user's or a service can't be ended: the row says "access denied" (and `processes.showAllUsers`
is off by default so those mostly don't show). CPU shows `–%` until two samples are 300 ms apart (half a second after the
list first shows). The rows re-sort every refresh with nothing typed, so a row can move under the selection (the
selection stays on it). Window titles come from GlazeWM's windows only: a process whose windows GlazeWM doesn't manage
(tray apps, hidden windows) counts as having none and Enter opens its actions. End process tree follows parent PIDs as
Windows records them; a child whose parent ended earlier isn't found.

Subtitle highlights for files found through their folders (2026-12-23) are checked through the pipe only (backlog, Check
by hand). A long path is cut with "…" on the right, so a word marked near its end may be out of sight. GlazeIndex doesn't
report which folder matched; any folder holding the word satisfies it, so every place is marked.

Ranking adjustments (2026-12-21) are checked on the work PC through the pipe only; the backlog's Check by hand has the
hands-on steps. Ranking one app lower can bring up another that also starts with the text ("Outlook (classic)"): rank
that one lower too. A window adjustment covers every window of its app, so lowering an Edge window lowers all Edge windows.

The category marks and the Present mode Ctrl hint are deployed at home. The live smoke check passed.
Still check 125% and 150% scaling, live browser profiles and the Ctrl hint on the presentation screen.

[Ranking statistics](audits/launcher-learning.md) · The live home page reports diagnostics on.
Only eligible successful picks count. Unfinished
searches, private results, browsing and workspace picker rows give no paired data. Observed ranks cannot
tell us what a user would have picked under a different order. A result missing from the candidate set
may still be open in the browser. Older logs have no paired ranks and can contain query text until pruned
or erased. The office Copilot setup still needs a real check.

The workspace picker and numbered results are live at home. Verify physical Ctrl and numpad input,
AltGr, both shortcut settings, a real browser extension and monitor changes after deployment.

Some single-instance apps reuse an existing window on launch. `@free` routes newly managed windows only.
Check real multi-monitor launches, slow starts and single-instance behavior after deployment.

The [Present mode replay](audits/present-mode-replay.md) records the earlier build. Check the revised captions
with an actual plugin refusal, physical AltGr and mouse input, mixed DPI, display hotplug, GlazeWM reconnect
and meeting capture. Unknown actions get generic labels. Private view protects launcher results only.

The [tray and Settings audit](audits/launcher-discovery.md) examples now have matching routes on the home PC.
F1 lists switches with a known local state. Per-rule checkboxes, the external index's hidden-file option
and individual plugins are outside the general switch list. Named plugin requests still work.
Named plugin jumps were tested with simulated plugin statuses. Verify with a connected plugin.
Unrecognized phrases can still produce weak Help matches. Use Ctrl+, for full Settings descriptions.
Present mode search was verified live with capture off. Check the settings jump, badge,
overlay, tray checkmark and switch together during a demo.

The home launcher now includes fixes for the [audited office build](audits/8b42967/README.md). Synthetic cases reproduced private
tab score storage, reset and logging gaps, long-query and profile collisions, date-sort overrides and project resume
discrepancies. The [local desktop check](audits/8b42967/README.md#local-desktop-check) verified the tab/app
pair and Help navigation on the new build. Office extension and two-profile checks remain open. Older ranking records cannot reliably identify private items.
Erase ranking history clears the active database, leaving the old import file, external backups and existing logs
alone. A persistent database failure can still lose pending edits on exit. Check the unsaved warning in Settings.
See [fixes and acceptance checks](audits/8b42967/fixes.md) and the remaining live checks in the backlog.

When two browser windows share an active tab title, the extension's window reference can be ambiguous. If no other
window identifies that connection's profile, two connections for the same browser process show numbered badges.
Profiles using a built-in Chrome avatar show initials when there is no selected local account photo to load.

What is built but not yet checked by hand is listed in [`backlog.md`](backlog.md#check-by-hand) (Check by hand); what each
change was checked with is in the git history of this file. The limits and behaviour to know about:

- **Clipboard preview selection and the image view** (2026-12-16): checked live with real mouse input (drag, double- and
  triple-click, the wheel, the Ctrl+K rows) and the pipe (Ctrl+Enter, Space, zoom keys, Esc); not yet with a screen
  reader or touch. The wheel reaches the preview because Windows sends it to the window under the pointer ("Scroll
  inactive windows when I hover over them", on by default); with that off, the wheel doesn't scroll it. Keyboard
  selection inside the preview isn't offered (the keyboard stays in the search box). `snapshot` doesn't show the
  preview; `snapshot:preview` does, selection included.
- **Result rows** (2026-12-15): the result list and (2026-12-16) the Ctrl+K action list reuse their row containers by
  position. A keystroke still costs about 20–60 ms to new rows and about 50 ms of CPU on the work PC,
  mostly WPF layout and software rendering of the visible rows.
- **Everyday questions** (roadmap S1–S4, 2026-12-12): Help's vocabulary is hand-written from the benchmark's dev
  phrasings. The [58-feature rerun](audits/8b42967/evidence.md#help-quality) found 20/36 held-out questions first
  and 25/36 in the first three (Tests › Feature-search benchmark lists what the rest
  need). "How to…" in All is off by default for that reason. It reads English only; other scripts are ignored, not
  matched. The typo rule needs five letters and one known word one edit away, so a typo in a short word or between two
  known words isn't read. Single words never get an offer; questions starting with a scope prefix (`?`, `.`, `<`…) go to
  that scope as before. Help knows the launcher's features, not Windows' own settings: `make text bigger` in Help lists
  loosely related features (in All the Windows Text size page answers it). Not yet checked by hand: the backlog's Check
  by hand.
- **The learned order** (`ranking.db`): the item keys in the query pairs and the pick log are salted hashes, but the
  salt is in the same file, so they only hide titles and paths from a casual look; the scores keep plain keys (as
  `usage.json` did) because the home screen's Recent rows need them. A window counts by its title, so a window whose title
  changes all the time (an unread count) learns little on its own; its app's group score still helps. Kp and the
  latch are tuned by guesswork until the pick log has a few weeks of data (`debug:ranking-report`). The tooltip and the
  Ctrl+K › Ranking line were checked in tests and the pipe only, not yet with the mouse or a screen reader.
- **The workspace keys need the launcher.** The supervisor restarts it at once after a crash and after a hang in about
  11 s; keys pressed in between do nothing. Without the supervisor (Quit, never started, or given up after a crash loop), a
  crash leaves the keys dead
  until GlazeWM or the supervisor is started again (the Start menu's GlazeLauncher starts the supervisor). The settle watch only fixes windows GlazeWM manages; an app that
  moves itself more than 30 s after a display change needs Ctrl+Alt+R.
- **The restart notification can go unseen.** Windows holds tray notifications back during Do not disturb / Focus assist
  and while a full-screen app runs, and shows none when the tray icon couldn't be added yet. `launcher.log` still has the
  line. A launcher the Start menu shortcut started while a supervisor waited to restart one runs unsupervised for a moment,
  until the supervisor replaces it.
- **The settings search matches words, not typos.** Every typed word must be in a setting's name, section, page,
  keywords or description (short words at a word start); a misspelt word finds nothing. Keywords live in
  `SettingsIndex.All`: a setting added to the window needs a row there (`SettingsIndexTests` fails until it has one).
- **PowerToys Run must stay off.** It takes Alt+Space: `RegisterHotKey` fails with error 1409, and the launcher retries
  every 5 s.
- **Run as administrator:** a cancelled UAC prompt logs nothing (ShellExecute on an AppsFolder item returns success and
  the prompt comes later), so the log can't tell a cancel from a launch. Whether GlazeWM, unelevated, can tile an elevated
  window is unchecked. Run as administrator on an app shortcut runs its target exe without the shortcut's arguments.
- **Opening through GlazeWM:** `--ensure` while the launcher is down starts an unsupervised copy (as `--show` does); a
  supervisor restarting the launcher at that moment replaces it (exit code 3). A deliberate second Alt+Space within the
  repeat delay plus 150 ms (650 ms by default) of the first, or of the launcher appearing, is ignored when the first
  press's key-up came before the launcher showed (a quick tap, or keys let go during a slow open), since it can't be told
  from auto-repeat; so is reopening that soon after Alt+Space closed it. Presses made while an open is still running are
  dropped on purpose. Press again after a moment. Why an open was slow (2.2 s and 907 ms on 2026-12-14, 300–900 ms a
  dozen times in a week) isn't known yet: a busy or hung front app didn't slow an open in a test (31–100 ms), and the
  `slow show:` line now says which step and whether the UI thread was computing or waiting.
  GlazeWM itself delivers presses late in bunches while it's busy (six within 44 ms once).
- **Clipboard history:** the size cap is approximate (the full-text index gives space back as it merges); queries of 1–2
  letters search only the newest 2,000 entries; several-word hits can take about 0.1 s with 100,000 entries (in the
  background); formats other than text, HTML, RTF, images and file lists aren't kept; a row deleted or pinned after it was
  bumped (copied again) stays as it is until the list refreshes. Paste into an elevated window only fills the clipboard
  (Windows blocks the Ctrl+V); apps that paste with another key (some terminals) still get Ctrl+V.
- **Browser tabs without the extension** come from the tab strips Chrome and Edge expose to accessibility (fullscreen
  windows and collapsed tab groups unchecked). Only each window's active tab has a read URL; background tabs get a guess
  from History, the newest visit with that title (marked `?` when History has several). An address bar being typed in is
  taken as the URL until the next open. A window without an address bar (an app window) walks its whole tree (180 nodes).
  The copies of `Favicons` and `History` can be tens of MB; they're refreshed at most once a minute. With
  `favorites.detectOpen` on and favorites present, the address bars are read on every open.
- **The browser extension:** favorites' open status still comes from the built-in reader. A page alias finds the
  extension's tab only when the extension sends the tab's address; without one it falls back to "Page · not open".
  Superseding is per browser process, so a second profile of the same browser without the extension loses its built-in
  rows too. Hover capture switches tabs for about 200 ms and changes the browser's last-used order. Edge asks at each
  start whether to turn off an unpacked extension. A launcher update leaves a running host on its old copy until the
  browser closes the port; the renamed copy is deleted at a later start.
- **Favorites:** Enter's check for an open tab selects each candidate tab for a moment (up to 600 ms each).
- **Pictures and previews:** a page that changed without changing its title keeps its older picture (with its age); a
  window DWM refuses has no preview.
- **Explorer tabs:** only windows GlazeWM manages are listed and reused. Reading and switching share the shell worker with
  icon loading, so a hung Explorer delays icons (never typing), and a new tab can hold the worker for about 6 s.
- **The window in front (`#`):** Explorer's selection is read when the launcher opens. In the `#` list Ctrl+1–9 runs list
  rows, not workspaces (`#3` ↵ is the typed way). GlazeWM 3.10.1 reports `shownOnTop: false` for windows it keeps on top,
  so the launcher reads `WS_EX_TOPMOST`: a floating window that is topmost on its own also shows "Stop keeping on top".
- **Desktop workflows (W1, W2, W3, W5; 2026-12-12):** Search inside this folder uses folder browsing, so its deeper matches
  stop at 40 (Ctrl+F for all files). Recent windows sees only GlazeWM's focus events: a window GlazeWM doesn't manage
  never counts, and a browser window shows only after the launcher has read its profile (the next open). Combine
  duplicates pairs a favorite only with a tab whose URL is exactly the favorite's (Chrome's address bar may hide `www.`,
  so such a page stays two rows), and a file only with an editor tab from a plugin with the identity capability (VS Code
  extension 0.2.0). An exact tab in Recent windows (W4) needs the extension's activation to reach the launcher within
  300 ms of the window's focus, and a visit that never named an item stays a plain window row; VS Code's side was
  checked with fixtures only. Review links (W6): Focus local checkout and Back to review need the VS Code extension 0.2.0
  for the editor's folders (without it, the review side offers Open local checkout with ›); Back to review switches only
  to the extension's live tabs, not the launcher's own tab rows; the address in front comes from the extension's tab in
  front or the address bar read at the launcher's open.
  Projects (W7): pages are offered and checked only through the browser extension (the launcher's own tab reading
  doesn't say which profile a tab is in), editor folders only through the VS Code extension 0.2.0 (checked with fixtures
  only); without them those members are unknown. Open missing closes the launcher (opened windows take the focus), so
  it can't be stopped halfway; it opens at most 20 members. A page is matched as Combine duplicates matches it (W5: the scheme left out, the host in
  any case, path, query and fragment exact), so a tab that moved to another `#…` of the page counts as missing.
- **Typed paths:** a share listed directly is capped at 2,000 items and kept 30 s.
- **Aliases:** a page alias is the exact address, so a page whose address changes as you use it (a mail inbox) is found
  only at that address.
- **Windows a tray app hid** before the launcher started (or while GlazeWM was down) aren't known, so the app's Open
  relaunches it instead. Store apps whose process name doesn't match their package may need an entry in
  `PackagedProcessAliases`.
- **Choose an app…** asks GlazeIndex for 40 `.exe` hits; a program with more copies than that can still push another out.
- **UEFI firmware settings** needs administrator rights (Windows refuses the firmware boot flag otherwise), so on an
  account without them the UAC prompt can only be declined.
- **The tray icon's** menu is the plain Windows menu (light). A crashed launcher's icon stays until the pointer passes over it.
- **The focus border:** around a window Windows 11 doesn't round, only the ring's outer edge is round. A foreground window
  GlazeWM doesn't manage (the launcher, a tray menu) leaves the ring on GlazeWM's focused window, as GlazeWM's border does.
- **Windows actions** (Lock, Sleep, Shut down, …) have never been run by an agent, on purpose.
- **The cheat sheet's** in-launcher key list (`InLauncher`) is kept in step with `HandleKey` by hand.
- **Accessibility:** the names, roles and the announcer's text were checked over UI Automation (every Settings page and the
  popup), but no one has listened with Narrator or NVDA yet. The colours are fixed: Windows contrast themes aren't followed,
  and the faint text (`FaintBrush`) is below WCAG AA on the search box face (4.3:1, the placeholder) and on the selected
  row (2.9:1, an action's detail). WPF doesn't follow Windows' "Make text bigger". See the backlog.

**Testing tip:** a throwaway WinForms window (`[System.Windows.Forms.Application]::Run($form)` from a background PowerShell)
is a safe target for window tests. To see a `snapshot`, have GlazeWM copy it out of the real `%LOCALAPPDATA%`
(`command shell-exec --hide-window cmd.exe /c copy /y %LOCALAPPDATA%\GlazeLauncher\snapshot.png <folder>`), because the
agent's shell only sees its redirected copy.
## Backups

2026-12-24 · Before the monitor fix, the launcher's files went to `%USERPROFILE%\.glzr\launcher\before-monitor-fix-20261224-214905\`,
and `settings.json` and `ranking.db` to `%LOCALAPPDATA%\GlazeLauncher\before-monitor-fix-20261224-214905\`. The temporary
clipboard copy was removed after its 59 images matched the live ones and all 107 entries had loaded.

2026-12-24 · Before the 2026-12-24 office release at home, the launcher's files went to
`%USERPROFILE%\.glzr\launcher\before-office-20261224-20261224-201907\`, and `settings.json` and `ranking.db` to
`%LOCALAPPDATA%\GlazeLauncher\before-office-20261224-20261224-201907\`. The temporary clipboard copy was removed after its 59
images matched the live ones and all 103 entries had loaded.

2026-12-19 · Before deploying category marks and the Present mode Ctrl hint, backed up the 13 launcher
runtime files under `%USERPROFILE%\.glzr\launcher\before-category-marks-20261219-191508\`.
Settings were unchanged. Removed the temporary clipboard copy after verifying database integrity,
existing entry hashes and image contents.

2026-12-19 · Before deploying ranking statistics, backed up the 13 runtime files under
`%USERPROFILE%\.glzr\launcher\before-ranking-stats-20261219-180710\`. The settings backup is
`%LOCALAPPDATA%\GlazeLauncher\settings.json.before-ranking-stats-20261219-180710` and the pre-migration
ranking database is in `%LOCALAPPDATA%\GlazeLauncher\before-ranking-stats-20261219-180710\`.
Removed the temporary clipboard backup after verifying all entries and image hashes.

2026-12-19 · Ranking statistics ran against temporary databases and an isolated WPF host. No deployment,
settings edits or live database migration. No live backup needed.

2026-12-19 · Learning audit used read-only aggregates and isolated synthetic tests. No live files changed
or needed backups. Personal counts stay outside the repository.

2026-12-19 · The previous 13 runtime files are in `%USERPROFILE%\.glzr\launcher\before-workspaces-20261219-171137`.
The settings backup is `%LOCALAPPDATA%\GlazeLauncher\settings.json.before-workspaces-20261219-171137`.
After confirming all 49 clipboard entries and 36 images, removed the temporary clipboard copy.

2026-12-19 · Picker, number and discovery checks used temporary settings and simulated windows. No live changes.

2026-12-19 · The free workspace checks used a local publish and isolated WPF host. No live files changed.

2026-12-19 · The launcher folder contains `before-present-20261219-163150` with the previous runtime files.
The launcher settings backup ends in `.before-present-20261219-163150`. Verified retention of all clipboard
entries and images after restart and removed the temporary unencrypted clipboard copy.

The 2026-12-19 Present mode review used a separate WPF host without starting input hooks. No live changes or backups.

- Home deployment on 2026-12-19. The previous launcher files are in
  `%USERPROFILE%\.glzr\launcher.before-discovery-20261219-154138`. The preferences backup is
  `%LOCALAPPDATA%\GlazeLauncher\settings.json.before-discovery-20261219-154138`. The temporary clipboard
  copy was removed after verifying that entries, pins and image files survived the restart.

The 2026-12-19 settings search and F1 switch checks used an isolated WPF host and fresh preferences. No live files needed backups.

The 2026-12-19 Present mode command and discovery audit used a separate WPF host. No installed files changed or needed backups.

The 8b42967 release audit and local desktop checks used isolated test data. The temporary Chrome profiles and test databases were removed. No live files were edited or backed up.

Live files are backed up before each change (the rule in `PROJECT_STATE.md`). On the work PC the installed folder is
copied aside as `<install>.before-<change>-<yyyyMMdd-HHmmss>` (one per deploy since 2026-11-30); at home, up to
2026-12-05, as `.glzr\launcher\before-<change>-<timestamp>\`. Launcher settings copied for a live check are
`%LOCALAPPDATA%\GlazeLauncher\settings.json.before-<change>-<timestamp>` and were put back after it. Delete them once a
change has run for a while; the git history of this file lists each one.

- At home (2026-12-19), `.glzr\launcher\before-office-20261217-20261219-093834\` holds the launcher and supervisor before
  the 2026-12-17 office release; `settings.json` and `usage.json` in `%LOCALAPPDATA%\GlazeLauncher\` have copies with the
  same suffix.
- On the work PC (2026-12-16), `<install>.before-clipboard-preview-20261216-160946` and
  `%LOCALAPPDATA%\GlazeLauncher\settings.json.before-clipboard-preview-20261216-160946` before the selectable clipboard
  preview and the image view. Settings weren't changed.
- On the work PC (2026-12-16), `<install>.before-perf2-20261216-113821` and `%LOCALAPPDATA%\GlazeLauncher\ranking.db`
  (and `-wal`, `-shm`) and `settings.json` `.before-perf2-20261216-113821` before the performance fixes (see the change
  log). Settings weren't changed; ranking.db's pairs and scores were the same after the deploy.
- On the work PC (2026-12-16), `<install>.before-supervisor-20261216-101737` and
  `%LOCALAPPDATA%\GlazeLauncher\settings.json.before-supervisor-20261216-101737` before the restart notice and `--open`
  (settings weren't changed), and `%USERPROFILE%\.glzr\glazewm\config.yaml.before-supervisor-20261216-100739` before its
  startup line moved from the launcher to `GlazeSupervisor.exe`.
- On the work PC (2026-12-15), `<install>.before-alt-space-20261215-202819` and
  `%LOCALAPPDATA%\GlazeLauncher\settings.json.before-alt-space-20261215-202819` before the Alt+Space fixes (see the change
  log; settings weren't changed), and `%USERPROFILE%\.glzr\glazewm\config.yaml.before-alt-space-20261215-202819` before
  its Alt+Space line moved to `GlazeSupervisor.exe --ensure` (copied into the install folder, which had no supervisor).
- On the work PC (2026-12-15), `<install>.before-row-reuse-20261215-190744` and
  `%LOCALAPPDATA%\GlazeLauncher\settings.json.before-row-reuse-20261215-190744` before the result rows were reused (see the
  change log). Settings weren't changed.
- On the work PC (2026-12-12), `<install>.before-everyday-language-20261212-143541` before everyday language (roadmap
  S1–S4), with `%LOCALAPPDATA%\GlazeLauncher\ranking.db` (and `-wal`, `-shm`) and `settings.json`
  `.before-everyday-language-20261212-143541`. The live `settings.json` has `search.featureSuggestions` turned on for the
  trial (the backup has it as before).
- On the work PC (2026-12-12), `<install>.before-roadmap-fixes-20261212-105104` before the roadmap bug fixes R1–R7 (see
  the change log); GlazeIndex's backup is in [indexer.md](indexer.md#backups).
- At home, `.glzr\launcher\before-tab-profiles-20261211-121849\` holds the launcher before tab subtitle search and profile badges.
- At home, `.glzr\launcher\before-settings-search-20261209-212547\` holds the previous launcher. The corresponding
  settings backup ends in `.before-settings-search-20261209-212547`, and the first office supervisor executable was
  saved as `GlazeSupervisor.exe.before-hang-watchdog-20261209-212901`.
- On the work PC (2026-12-09), `<install>.before-smart-ranking-20261209-221839` and
  `%LOCALAPPDATA%\GlazeLauncher\usage.json.before-smart-ranking-20261209-221839` before the learned result order (see the
  change log); `usage.json` itself is also left as it was by the import.
- On the work PC (2026-12-09), `<install>.before-settings-search-20261209-100958` before the settings pages and search (see the change log).
- On the work PC (2026-12-08), `<install>.before-toggle-debounce-20261208-133540` before one press toggles once (see the change log).
- On the work PC (2026-12-08), `<install>.before-backlog-20261208-014808` before the launcher backlog batch (see the change log).
- On the work PC (2026-12-08), `<install>.before-a11y-20261208-004807` before the accessibility changes (see the change log).
- On the work PC (2026-12-07), `<install>.before-launcher-polish-20261207-235812` before the polish series and the
  browser host (see the change log); the relay's `*.old-20261207-230830` files were deleted once Edge ran the new host.
- On the work PC (2026-12-07), `<install>.before-console-apps-20261207-230824` before console apps showed their open windows.

## Change log

One entry per day, newest first. What each change touched, how it was checked and what it left is in the commit messages
and in the git history of this file (`git log -p -- docs/launcher.md`).

### 2026-12-24
- **Connecting a second monitor on the left no longer breaks the workspaces** (`WorkspaceBindings.cs`,
  `WorkspaceManager.cs`). With one monitor all six groups pointed at monitor 0. A monitor joining on the left takes index
  0, so GlazeWM moved every workspace there, opening the next one on the emptied monitor each time, until all 60 were
  used ("No workspace config available to activate workspace") and the main monitor had none. Now a group without a monitor
  gets an unused index, a monitor without a workspace gets one before the moves, and the clean-up no longer reopens
  workspaces GlazeWM had already removed. New `WorkspaceMonitorChangeTests.cs`, whose tests fail without each part. All
  2,090 launcher tests and the smoke check's 66 checks passed. At home the first sync repaired the broken state (11–15
  back on the main monitor). Not yet checked by reconnecting the real monitor.
- **Deployed the 2026-12-24 office release at home** (launcher only; the supervisor and browser host didn't change). All
  2,077 launcher tests passed. `clipboard.keepAfterRestart` was checked before the quit and the clipboard history
  survived the restart. The smoke check's 66 checks passed; Edge was skipped (host not registered). `&` listed programs with CPU
  and memory and `;` opened empty, both through the pipe; nothing was ended and no search was recorded. The first open
  logged `slow show: 215 ms` (188 ms of UI-thread CPU, one full GC).
- **Browser extension 0.3.1 connected from both Chrome profiles at home**, after the user loaded it unpacked. None had
  connected since 2026-12-19, when its ID changed. The launcher received 7 tabs with the `identity`, `activeItem` and
  `focusAck` capabilities. Switching to a tab wasn't checked.

### 2026-12-23
- **Recent searches (`;`)** (the user's idea: look up and re-run recent searches; design questions answered 2026-12-23:
  only searches that opened a result, Enter re-runs, `;`, keep 200, scope only by default, recording on, never in the
  Clipboard and Env scopes, ↑ unchanged). New `SearchHistory.cs` (the store, `search-history.db`) and
  `RecentSearchProvider.cs` (the scope, its actions, `Remember`, the clear command); `Search.cs` (`ResultKind.RecentSearch`,
  `SearchScope.RecentSearches`, `ScopeToken` / `ScopeFor`, the home section's own size and `; for all` header),
  `Sections.cs` (chip and section), `SearchSettings.cs` / `Settings.cs` / `SettingsStore.cs` (`search.providers.recentSearches`,
  `search.sectionSizes.recentSearches`, `search.recentSearchesKeep`, `home.recentSearches`), `Actions.cs`
  (`Committed`), `UsageStore.cs` (`PickContext.Box`, the box text, never stored in `ranking.db`), `ResultActions.cs`
  (`ThenScope`, `ThenOpen`), `MainWindow.*` (re-run in a scope, Open again waiting up to 3 s for the result),
  `RankingMath.cs` (the scope and kind are private to ranking), `ResultMarks.cs` (a clock mark), `PluginProtocol.cs`
  (`;` taken), `FeatureCatalog.cs` / `HelpSearch.cs` / `FeatureMatcher.cs` (Help: "Search again"), the settings window
  (Home screen rows, Search & ranking's provider row, kept count and Clear) and `SettingsIndex.cs`, `Hints.cs` (the Open
  again hint), `App*.cs` (wiring).
  Tests: `RecentSearchTests.cs` (10) and the scope, section, footer and catalog tests updated.
- **Processes `&`: the launcher as Task Manager** (the user's idea; decisions agreed with them: prefix `&`, 0 rows in
  All, one row per program with a typed PID listing one process, Enter switches to its window, Ctrl+Delete arms End and ↵
  runs it, End process tree and End all instances, protected rows, only this user's processes, a 2 s refresh while shown).
  New `ProcessTable.cs` (sampling, the system-call parser, `Win32ProcessSystem`) and `ProcessSearchProvider.cs` (rows,
  actions, ending, `ProcessProtection`); the tables (`ResultKind.Process`, `SearchScope.Processes`, `Scopes.List`,
  `Sections.All`, `SectionOrder`, `ProviderSwitches`, `SectionSizes`, `ResultMarks.cs`, `RankingMath.IsPrivate`),
  `PluginParser.TakenPrefixes` (`&`), `Settings.cs` / `SettingsStore.cs` (`processes.*`), the Windows & preview page and
  the provider row on Search & ranking (`SettingsWindow.xaml`, `SettingsWindow.General.cs`, `SettingsIndex.cs`), Help
  (`FeatureCatalog` `process.end`), Present mode captions, `Glyphs.cs`, `LauncherKeys.cs` (Ctrl+Shift+E on Open file
  location), `App.Composition.cs`. `ResultConfirmation` remembers the action a chord armed (`ArmedActionId`, kept through
  `Carry`) and `MainWindow.TryShortcut` arms a confirm action's chord on the result list instead of ignoring it. Tests:
  `ProcessTests.cs` (14) and the scope, section and footer tables; all 2,077 launcher tests passed (with Recent searches).
- **Subtitle highlights for files found through their folders** (the user: `base acti .bat` found `Start-Activator.bat`
  because "base" is in its folder, but only the title was highlighted). Audited every provider: those that match text in
  the subtitle already marked it (`SubtitleMatchStart`); the gap was GlazeIndex results, whose title marks
  (`FixedTitleMatches`) skipped the subtitle. New `ResultItem.FolderStart` (marks only, no effect on ranking, unlike
  `SubtitleMatchStart`) and `FileSearchProvider.FolderMatches`, which follows `indexer/src/search.rs`: a word in the
  name isn't marked in the path; any other word is marked at every place in the folders (below the drive); filters and
  the loose `*` are skipped; a path fragment marks the folders it named. Set for file search hits (interim rows and the
  sort-by-date subtitle too) and typed-folder searches (`PathSearchProvider.InFolder`, the part under the typed folder);
  not for recents or folder browsing. Tests: `IndexClientTests.cs` (the round trip through a fake GlazeIndex and 12
  matching cases).

### 2026-12-21
- **Rank a result lower or higher** (ranking adjustments). New `RankAdjustments.cs`; `Search.cs` (the steps per result in
  `Add`, `Ranked.CompareGroup`, no latch for a result ranked lower, no combining of rows with different steps, Top matches
  skips a result ranked lower), `ResultItem.cs` (`RankSteps`, `AdjustKey`, `AdjustLabel`, the tooltip note),
  `BrowserTabSearchProvider.cs` and `PluginSearchProvider.cs` (a tab's site key), `RankingActions.cs` (Rank lower / higher /
  Always last / Reset rank), `SearchSettings.cs` and `SettingsStore.cs` (`search.rankAdjustments`), the Search & ranking
  page (`SettingsWindow.xaml`, `SettingsWindow.Search.cs`) and `SettingsIndex.cs`, `FeatureCatalog.cs` (Help: "Rank a
  result lower or higher"), `Hints.cs` and `MainWindow.Search.cs` (the hint after moving below the top result). Tests:
  `RankAdjustmentTests.cs` (9; the Outlook case, levels, first/last, pin and latch, home screen, window and tab keys,
  actions, a hand edit, the hint); all 2,037 launcher tests passed. Deployed on the work PC and checked through the pipe
  (see the backlog's Check by hand for what's left).

### 2026-12-19
- **Deployed category marks and the Present mode Ctrl hint at home.** Updated GlazeLauncher.exe,
  GlazeLauncher.dll and the PDB. Restarted GlazeSupervisor through GlazeWM. All 13 installed runtime
  files matched the Release build. All 2,028 launcher tests and the live smoke check passed. Chrome
  connected with extension 0.2.0. The check skipped Edge because its host is unregistered.
  Mixed-DPI and live presentation checks remain open.
- **Category marks and Ctrl guidance.** `ResultMarks.cs`, `ResultItem.cs`, the search providers and
  `MainWindow.xaml` distinguish 23 result types. `MainWindow.Search.cs` and `MainWindow.Scopes.cs` keep
  category and profile tooltips available and resolve clicks on badges to their row. `MainWindow.Input.cs`,
  `MainWindow.Presentation.cs` and `PresentMode.cs` add a delayed Ctrl explanation and cancel pending hints
  on another key, release or pause. All 2,028 Release tests passed. Previewed with sample results and
  simulated Ctrl holds. Deployment and live checks remain open.
- **Distinguish apps, windows and tabs.** `MainWindow.xaml` draws a window frame and three subtitle
  shapes using `ResultItem.Target`. The app, window, browser tab, Explorer tab, plugin and recent item
  providers identify the actual target independently of the ranking section. Tested with matching
  Jellyfin titles, mixed Chrome results, Ctrl numbering, closed page aliases and tabs in Recent windows.
  All 2,018 Release tests passed. Deployment and mixed-DPI verification remain open.
- **Deployed ranking statistics at home and enabled local diagnostics.** Replaced GlazeLauncher.exe,
  GlazeLauncher.dll and its PDB. All 13 runtime files match the tested Release publish. Only
  `search.rankingDiagnostics` changed in settings.json. Verified database integrity and unchanged row
  counts through the v1 to v2 migration. Restarted via GlazeWM and verified “Diagnostics on” in the
  live Settings page without recording a test pick. The smoke check passed with its UI, test-window
  and indexing probes skipped. Real paired results will accumulate with use.
- **Ranking statistics and same-search comparisons.** `Search.cs`, `NumberedResults.cs`, `MainWindow`,
  `UsageStore.cs`, `RankingDb.cs` and `RankingSession.cs` now track the first eligible row, count candidates
  once and compare each eligible pick against the previous scoring rule. `RankingSummary.cs`,
  `RankingReport.cs`, `SettingsWindow`, `SettingsIndex.cs` and `FeatureCatalog.cs` expose aggregates through
  Settings, search, F1 and the text report. Verified migration, privacy, visibility and ranking in
  `RankingStatisticsTests.cs` and `LearningAuditTests.cs`. Checked isolated WPF at 940×660 and 680×420.
  All 2,016 Release tests passed. Diagnostics remain opt-in. Real office measurements remain open.
- **Learning audit.** Added [results and follow-up order](audits/launcher-learning.md) and
  `launcher.Tests/LearningAuditTests.cs`. Six paired replays compared learned and legacy ordering.
  The office Copilot fixture retained both destinations. All 2,005 Release tests passed. The statistics work above follows up on the measurement gaps.
- **Deployed the workspace picker and numbered results at home.** Updated GlazeLauncher.dll and its PDB,
  then started the existing supervisor through GlazeWM. All 13 files matched the tested Release publish.
  Verified the live `chrome @` picker and F1’s `what's new` list without launching apps or moving windows.
  The smoke check passed with its UI, test window and indexing probes skipped. Edge has no registered browser
  host here. Check physical input and real moves separately.
- **Workspace picker and discovery**. `WorkspacePicker.cs`, `FreeWorkspaces.cs`, `MainWindow.*`,
  `Search.cs`, `ActionKits.cs`, `PluginSearchProvider.cs` and result models support `@`, `#@` and free moves.
  `NumberedResults.cs`, `LauncherKeys.cs`, settings and XAML add Ctrl+digit activation and a compatibility switch.
  `Hints.cs`, `FeatureCatalog.cs` and `HelpSearch.cs` add independent reminders and F1’s What’s new section.
  Added `WorkspaceDiscoveryTests.cs` and updated feature and plugin tests. Fixed a stale error surviving reopen.
  All 1,997 Release tests passed. An isolated WPF host covered bare and app pickers, `#3`, `#@3`, `#@free`,
  free moves, follow and stay, a changed preview, F1, Ctrl+2 and its workspace compatibility setting.
  Physical input checks are outstanding.
- **Open on a free workspace**. Added `@free` and an application Ctrl+K action in `Matching.cs`,
  `Search*.cs`, `ActionKits.cs`, `ActionContract.cs` and `MainWindow.*`. `FreeWorkspaces.cs` and `Actions.cs`
  select and recheck the destination, reserve it during launch and support Shift to stay. Added F1 examples
  and Present mode captions in `FeatureCatalog.cs`, `LauncherKeys.cs` and `MainWindow.Presentation.cs`.
  Covered by `FreeWorkspaceTests.cs`, `ActionTests.cs` and a WPF check with simulated GlazeWM and app launches.
  Physical monitor checks remain open.
- **Deployed Present mode at home.** Updated GlazeLauncher.exe, DLL and symbols and restarted through GlazeWM
  and the existing supervisor. All 13 published files matched the Release build. Verified `present`, `preview keys`
  and `hide keys` in the running launcher with the mode off. The live smoke check passed with UI, test window
  and index file probes skipped. Physical input, actual captions and sharing still need a demo.
- **Present mode implementation.** `Present*.cs`, `MainWindow.*`, actions and providers now separate safe captions
  from personal details, use actual handlers, correlate plugin outcomes and cap the visible stack. Updated the
  tray, App wiring, search, F1, Settings and tests. Added pause, clear, replay, preview, private view, presets,
  display safeguards and optional Zebar notifications. Verified with the Release suite and a separate WPF host
  using fake input. Physical checks remain open.
- **Present mode audit.** Added [findings](audits/present-mode.md) and [replay cases](audits/present-mode-replay.md).
  The 132 selected tests passed. The replay exposed additional cases for the next implementation pass.
  No runtime changes.
- **Deployed the audit and discovery changes at home.** Published the Release x64 launcher, verified
  the installed files and restarted through GlazeWM and the existing supervisor. Confirmed both
  `turn off` and `turn on` on the running F1 screen, including state badges and descriptions.
  Settings were byte-identical after the restart. All 1,943 launcher tests passed.
- **F1 for incomplete requests.** `turn off` used to show only Remove something from Recent.
  `SettingLinks.cs` and `SettingsIndex.cs` now list switches by state and filter partial names.
  `MainWindow.Help.cs` and `App.Composition.cs` pass current state to `HelpSearch.cs`. Descriptions also
  appear on configuration results in `SearchProviders.cs`. Added state and typing checks in
  `SettingLinkTests.cs`. All 1,943 tests passed. Verified the switch badges and partial queries in a separate
  window.
- **Launcher settings from search and F1.** Added `SettingLinks.cs` and named controls in `SettingsIndex.cs`.
  `SearchProviders.cs` and `App.Composition.cs` offer a settings jump. `HelpSearch.cs`, `ResultItem.cs` and
  `MainWindow.Help.cs` route the selected Help row, including the separate clipboard confirmation workflow.
  `SettingsWindow.Search.cs` and `SettingsWindow.Find.cs` share provider names and preferred destinations.
  `SettingLinkTests.cs` covers routing and ordinary matches. All 1,936 tests passed.
- **Present mode from All and Commands.** `SearchProviders.cs` and `App.Composition.cs` expose the current session
  state and dispatch the displayed on/off request through `App.xaml.cs`. Added a Ctrl+K settings jump and updated
  `FeatureCatalog.cs`, `SettingsIndex.cs`, `SettingsWindow.Find.cs` and `SettingsWindow.xaml`. Added coverage in
  `ProviderTests.cs`, `SettingsIndexTests.cs` and `FeatureCatalogTests.cs`. [Discovery audit](audits/launcher-discovery.md)
  covers the tray and all 15 settings pages. A live overlay check remains.
- **Local desktop check and Settings visibility.** A separate WPF test host loaded the published launcher DLL,
  GlazeWM windows, installed app names, live Chrome tabs and a fresh ranking database. Terminal and the test tab
  stayed first and second in either order through 22 learned-query checks. F1 found learning but left Reset and
  Erase offscreen. Grouped the controls in `SettingsWindow.xaml`, revealed them together in `SettingsWindow.Find.cs`
  and narrowed the diagnostics keywords in `SettingsIndex.cs`. Verified at 940×660 and 680×420. All 1,881 tests
  passed. See [test details](audits/8b42967/README.md#local-desktop-check). No restart, live edits or backups.
- **Audit follow-up.** `Actions`, the tab/window providers and `RankingMath` isolate
  private results and profile identities. `UsageStore`, `RankingDb`, Settings and the report separate optional
  diagnostics, retries, reset and erase. `Search` respects explicit sorts. Both clipboard switches confirm deletion.
  `ProjectService` limits each confirmation to its preview. `FeatureCatalog` and `FeatureMatcher` extend F1 vocabulary
  and link to learning controls. Added `ReleaseAuditTests.cs` with synthetic profiles, plugin, sort and database failures.
  All 1,881 launcher tests passed. The isolated tests used temporary profiles.
- **[Office release audit](audits/8b42967/README.md).** Added the review, evidence, ten replay probes, this guide
  and backlog follow-ups. The 1,864 launcher tests passed twice. The simulated extension kept both Copilot choices.
  The original audit preceded the source changes above. The real office browser check remains open.
- **Deployed the 2026-12-17 office release at home** (89 commits, launcher and supervisor). The Release build had zero
  warnings and all 1,864 launcher and 6 supervisor tests passed. The first start imported 415 scores from `usage.json` into
  `ranking.db`. The smoke check passed. The first open after the start logged `slow show: 282 ms` (219 ms of UI-thread CPU
  and one full GC, on the second monitor), although the warm-up had run; see the backlog's Slow opens.
- **The deploy's restart deleted the clipboard history:** `clipboard.keepAfterRestart` was `false` at home, and nobody warned
  the user. The launcher didn't set that: the default is `true`, and an old `clipboard.persist: false` doesn't carry over
  (`ClipboardHistoryTests`). The file had it since the 2026-12-09 deploy, whose entry below says retention was kept off.
  Nothing could be recovered. It was turned on the same day at the user's request (`settings.json.before-keep-clipboard-…`
  next to it). The user wants the history kept by default, so deploys must not turn it off; Build and deploy says to check.
- **VS Code extension 0.2.0 installed**; its 27 tests and the browser extension's 26 passed. Open VS Code windows need a
  reload, and Chrome's unpacked extension needs its Reload button, before the new capabilities are used.

### 2026-12-16
- **Clipboard preview: select part of an entry, highlights, wrapping and a large image view** (the user: "did we did the
  feautre that allows in clipboard preview to select speific text ? if we want to copy part of the text that was
  copied ?"; no key to step in: "why do we need a key? instead we can make the text selectable and copiebale with the
  mouse, no ?"). See Using it › the preview.
  - Focus: WPF's own text selection needs keyboard focus, which would activate the preview and hide the launcher, so the
    preview keeps `MA_NOACTIVATE` and does the selection itself; in content mode it drops `WS_EX_TRANSPARENT`
    (`PreviewWindow.cs`). `DeactivationGuard.ShouldHide` takes the launcher's own windows (`SelectionHold.cs`).
  - New `PreviewText.cs` (lines, runs, offsets, word / line at, `PreviewHighlights`), `PreviewTextView.cs` (the view, its
    mouse selection and selection painting, thin scroll bars, RTF highlights), `ImageZoom.cs`, `ImageViewWindow.cs`,
    `MainWindow.ImageView.cs`.
  - `ClipboardSearchProvider.cs`: `PreviewSelection` and `ViewImage` (wired in `App.Composition.cs`); Paste selection and
    Copy selection (Ctrl+C) after Paste while there's a selection; View large on image rows with `Chords.Alternate`
    (Ctrl+Enter matched nothing on clipboard rows and fell back to Paste; it's in `ActionContract.OwnChords` so
    `actions.consistent` keeps it). `ClipboardPreviewTarget.Full`, `ClipboardPreview.MaxFullPixels`.
  - `LauncherKeys.cs`: `KeyCommand.ViewImage` on Space (empty box, a clipboard image selected; `KeyState.ImageRow`), and Keys
    entries for copying a selection and the image view; the footer says "Space view large" on an image with an empty box.
  - `preview.wrap` (`Settings.cs`, the Windows & preview page, `SettingsIndex`); `ClipboardPreview.TextAspect` takes it.
  - Help: `clipboard.part` ("copy part of a clipboard entry") and `clipboard.image` ("see a copied image bigger").
  - Accessibility: the text is a `RichTextBox` (TextPattern) named "Clipboard entry text"; the image view has a name and
    is announced with its size, zoom and keys through the live region; its fade follows Reduce motion.
  - Pipe: `snapshot:preview`, `snapshot:image`.
  - Checked: build 0 warnings, `dotnet test launcher.Tests` (1864 passed). Deployed to the work PC and checked with real
    mouse input and the pipe (see Known issues); not yet with Narrator.
- **Performance fixes 2–4, 6 and 7 from the 2026-12-14 check** (the user: "lets finish the performance impromvents"; fix 1
  was the row reuse on 2026-12-15, fix 5 GlazeIndex's, see [indexer.md](indexer.md)). The same results, order, ties,
  selection, learned order, pins, latch and combined rows; numbers in How it works › Search speed and the memory note.
  - `Search.cs`: `CombineDuplicates` keeps the surviving rows in one pass (it removed them one at a time, quadratic on a
    one-letter query), without a LINQ copy; `SearchContext.CombinesDuplicates` tells providers when the search combines,
    and `FavoriteSearchProvider` builds `Destination` only then (nothing else reads it). The candidate lists are kept for
    the next search (cleared; taken with `Interlocked`). The clock is read once per search for `UsageStore.Boost`.
  - `FavoriteSearchProvider.cs`: each favorite's address without the scheme, prefix, folder and subtitle are worked out
    once when the favorites are read, not per keystroke for every favorite.
  - `UsageStore.cs`: `PairIndex` (the pairs by their start, in their own order, so the weights add up exactly as in the
    scan); learning off looks up only the pin; at most 5,000 pairs (`Ranking.MaxPairs`; the weakest unpinned go at load and
    save). `ranking.db`'s format is unchanged.
  - `RankingDb.cs`: `Checkpoint` after `PruneLog`, on `Save` (quit) and on `Dispose`. ranking.db had stayed 4 KB since
    2026-12-09 with everything in a 2.7 MB `-wal`; after the deploy it's 92 KB with an empty `-wal`.
  - `ResultRows.cs`: the in-place update is `InPlaceRows<T>`; the Ctrl+K action list is bound once to one too.
  - Memory (fix 6): measured with `dotnet-gcdump` and `dotnet-counters` (installed as user tools); nothing clearly wasted, so
    documented instead (Rendering is software-only, below the 2026-12-15 figure).
  - Tests: the one-pass combine against the older loop on random rows (`DestinationTests`), the pair index against a scan,
    the pair cap, and the empty `-wal` after save and close (`SmartRankingTests`).
  - Checked on the work PC: deployed `0.1.0+af7b81c`; ranking.db's pairs, pins and scores hashed the same before and after;
    Ctrl+K (open, filter, clear, Esc, open again) shows the same rows with the first selected; Smoke-Check passed (one run
    failed "show opens the launcher" when something took focus 200 ms after it opened; the next run passed).
  - Left: the live keystroke cost is WPF's (layout and software rendering of the visible rows); allocations per row
    (`ResultItem` and its closures) remain, since building rows only for the shown candidates would change every provider.
- **Restart if it stops, a Start menu shortcut, and telling the user** (the user: "starting it up if it's down? … how can
  the user know it crashed and how can the user know it's up again?"). New section [Is it running?](#is-it-running).
  - `supervisor/main.rs`: `--open` for the shortcut (show the running launcher; else start the supervisor with `--show`,
    or an unsupervised `--ensure` start while a supervisor waits); restarts pass `--restarted` / `--restarted=hung`
    (`Start`, `launcher_args`); the give-up notice says to use the Start menu or restart GlazeWM (a reload isn't enough).
    Tests for the argument choice and the first-argument switches.
  - Launcher: `App.RestartNotice` and a one-time info notification "GlazeLauncher restarted" (`TrayIcon.Notify` takes
    `warning: false`); `GlazeSignalTests`. New `GlazeLauncher.ico` as the exe's icon (the tray tile at 16–256 px), for the
    shortcut; windows without their own icon (Settings in the taskbar) show it too.
  - Setup makes `GlazeLauncher.lnk` in the user's Start menu (installer/README.md); Smoke-Check reports the shortcut and
    warns when no supervisor runs.
  - On the work PC GlazeWM's startup line started the launcher directly (no supervisor, and the Alt+Space binding is
    off, so nothing restarted a stopped launcher); it now starts `GlazeSupervisor.exe` from the same folder.
  - Checked on the work PC: the 2026-12-15 supervisor took over the running unsupervised launcher ("replacing 1 running
    launcher(s)", one launcher, hotkeys registered) and restarted it after `debug:crash` (6 s from the error to the new
    process, which Windows spends ending the crashed one). After the deploy: `debug:crash` again restarted it at once with
    `--restarted` (`launcher started (pid …) after a crash`, then `restarted by the supervisor; telling the user`); the
    shortcut opened the running launcher in front; with the launcher and supervisor quit, `GlazeSupervisor.exe --open`
    (through GlazeWM's shell-exec) started a supervisor that opened the launcher. Smoke-Check passed (1 warning: the
    launcher's own Alt+Space). Supervisor `cargo test` and `clippy`, 1,848 launcher tests, Release build without
    warnings. Not seen yet: the notification itself on screen, and Windows Search listing the shortcut (backlog, Check by
    hand).
- **Alt+Space without GlazeWM's binding** (docs only): "Opening it through GlazeWM" now says the binding is optional,
  why one might leave it out (GlazeWM delivered the presses minutes late and bunched), the trade-off (Alt+Space can't
  start a stopped launcher), how to switch and how the log tells the paths apart. Checked with a synthetic Alt+Space:
  the launcher opened through its own hotkey. Smoke-Check (`installer/diagnostics/Smoke-Check.ps1`) ignores commented-out
  config lines now (they used to pass the binding check) and warns, rather than fails, when the binding is absent but the
  launcher registered Alt+Space; the launcher-log start lookup is one helper (`Get-LauncherLogSinceStart`) for both uses.
- **Ctrl+U moves the selection up**, next to Ctrl+P (the user: vim-style Ctrl+U up, Ctrl+N down, besides the arrows;
  Ctrl+N already worked). A second binding of `LauncherKeys.EmacsUp`, so the same rules: `navigation.emacsKeys`, Ctrl
  alone, everywhere Ctrl+P works (results, browsing, Help, the Ctrl+K list and its levels). The Keys list shows
  "Ctrl+P Ctrl+U". Plugins can't declare Ctrl+U any more (`PluginParser.ParseShortcut`; navigation wins, as for N and P);
  no plugin used it. Settings label and search words updated. Tests: `ActionTests`, `KeyCatalogTests`, `PluginTests`.

### 2026-12-15
- **Alt+Space opening late or several times** (the user: pressed, nothing, pressed again, then it opened several times one
  after another). From the log (200 opens 12-09 to 12-15): signal to first frame median 87 ms, p90 244 ms; warm (used in
  the last 10 min) median 81 ms, after more than an hour idle median 259 ms; slowest 2195 ms (2026-12-14 11:56, the next
  press handled 49 ms after the window appeared closed it, a third reopened it) and 907 ms (17:03, six signals queued
  meanwhile).
  - **Signal gate** (`SignalGate.cs`, `MainWindow.OnGlazeSignal`): a signal that arrived while its open or close was
    running is ignored; the 250 ms settle and the held-key window count from the window appearing or disappearing
    (`SignalGate.Changed`), not from the signal; `(arrived N ms ago)` in the log. Tests replay 11:56 and 17:03; live, with
    the new `debug:busy:<ms>` and `debug:signal`, a press during a 2 s busy open and two after it left it open and a press
    1.4 s later closed it.
  - **Show first** (`FrontWindow.cs`, `Native.StoredWindowText`, `Native.ProcessExePath`): the window in front is read on a
    worker thread (at most 30 ms wait; late rows follow through `FrontWindowSource.Resolved`), without sending it a
    message. Tested first: an open over a busy front app (UI thread asleep 2.5 s) took 31–100 ms and over a hung one
    (7 s) 44 ms with the old build, so the planned move of the foreground hand-off off the UI thread wasn't made.
  - **Timing** (new `ShowTiming.cs`): `slow show:` / `slow hide:` lines at 100 ms or more with step times, UI-thread
    CPU, page faults and full GCs; `debug:showtiming`. Warm opens measured 26–70 ms.
  - **Warm-up** (`MainWindow.WarmUp`, `App.Composition`): lays out and draws the hidden home screen 3 s after start and
    after unlock. The first open after a start was 292–333 ms (214 ms in the first `Show`, CPU-bound), now 99–139 ms
    (293 ms once right after a publish); the warm-up costs 150–350 ms of idle CPU. Whether it helps after a long idle
    without a lock isn't known; the timing lines will show it.
  - **No launcher start per press** (`supervisor/main.rs`): Alt+Space runs `GlazeSupervisor.exe --ensure` (about 50 ms,
    under 30 ms of CPU; 2 s on its very first run, the security software's first look) instead of `GlazeLauncher.exe
    --ensure` (about 420 ms, 350 ms of CPU, every press). `installer/glazewm.yaml`, the installer's config update
    (installer/README.md), Smoke-Check and `KeyCatalog.DrivesLauncher` follow.
  - Checked: all launcher tests, Release build without warnings, `cargo test` and `clippy` for the supervisor,
    `Test-Setup.ps1`; deployed on the work PC (with `GlazeSupervisor.exe` next to the launcher, config line moved, GlazeWM
    reloaded): the binding's commands through GlazeWM opened and closed it with no process start, `--ensure` with the
    launcher stopped started and opened it, Smoke-Check passed. Left: the physical key over a while (backlog, Check by hand).
- **Faster result rows** (the 2026-12-14 performance check: a keystroke cost 85–165 ms and about 90–120 ms of launcher
  CPU, almost all WPF rebuilding the rows; the search is under a millisecond):
  - The result list is bound once to `ResultRows` (new `ResultRows.cs`) and updated in place by `MainWindow.ShowRows`
    (search, folder browsing, Help) instead of a new `ItemsSource` per keystroke, which threw every row container away.
    The readers of the list (`PickFor`, back from Ctrl+K, folder and Help returns, row errors) use `_rows`. Near the
    top, `ScrollResultsToTop` sets the offset instead of two `ScrollIntoView` calls; lower rows still use
    `ScrollIntoView` (the list keeps its offset across updates, as it did across a new `ItemsSource`).
  - The row tooltip runs `ResultItem.Why` when it opens (`ResultRow_ToolTipOpening`, `PrepareWhyTooltip`), not for
    every row on every refresh; the profile badge is a `ContentPresenter` with `WhenPresentTemplateSelector`, built
    only on rows with a badge (`ResultItem.ProfileBadgeVisibility` removed). `MainWindow.xaml`.
  - The pipe's `query:` and `key:` commands are no longer logged (`App.xaml.cs`).
  - Checked: `ResultRowsTests.cs` (new), all launcher tests, Release build without warnings; deployed on the work PC
    and measured before and after with the performance check's scripts (How it works › Result rows are reused):
    latency to new rows about 2.5–4× lower, CPU per search 124 → 52 ms, private memory after 50 searches 302 → 172 MB
    (the before figure was from a launcher up for hours, the after one from a fresh start). Snapshots of the home
    screen, `co` and `cot` look as before; Smoke-Check passed. Not checked by hand: a row's tooltip on a learned
    result, the profile badge on a tab with several browser profiles, Narrator on a changing list (backlog, Check by hand).
### 2026-12-12
- **Desktop workflows, third batch** (roadmap W7, W8):
  - **W7, projects** (new `Projects.cs`, `ProjectService.cs`, `ProjectTests.cs`; `ActionFlags.Toggle` and
    `MainWindow.Actions.cs` `AfterKeepOpen`/`UpdateActionFooter`, `LauncherKeys.Checklist`, `ActionContract` keeping Save
    checked's Ctrl+Enter, `ActionKits.FrontWindow`, `PluginHost.AnyConnectedWith`, `ProjectSettings` and the Windows &
    preview page, `SettingsIndex.cs`, `FeatureCatalog` `project.save`/`project.resume`, `App.Composition.cs`): see Using
    it › Projects. Off by default. The checklist UI, its keys, the stable usage key and Open missing's R6 outcome were
    agreed with the user before building. Open missing closes the launcher and runs to the end instead of stopping when
    the launcher hides (the windows it opens take the focus).
  - **W8, other editors and terminals**: a decision record only, `docs/adapters.md` in the plugins repository (Visual
    Studio, JetBrains Rider, Windows Terminal and others; no prototypes).
- **Desktop workflows, second batch** (roadmap W4, W6; one commit each; W6 kept generic: the user's own address prefixes,
  no hosts built in):
  - **W4, exact tabs and documents in Recent windows** (`FocusHistory.cs` `ItemActivated`/`Entries`/`ForgetItem`, `ItemRef`,
    new `RecentItems.cs`, `WindowSearchProvider`, `App.Composition.cs`, `WindowActionSettings.RecentItems`, Windows &
    preview page, `SettingsIndex.cs`, `FeatureCatalog` `window.recent`): see Using it › Recent windows.
  - **W6, review links** (new `ReviewLinks.cs`, `PluginHost.ItemsWithUrl`/`InstanceWindow`, `ActionKits.FrontWindow`,
    `LauncherSettings.ReviewLinks`, `SettingsStore.cs`, Browser & tabs page, `SettingsIndex.cs`, `FeatureCatalog`
    `tab.review`): see Using it › The window in front. "Open changed file" from the brief isn't built (it needs the
    editor to check the file stays inside the checkout).
- **Desktop workflows, first batch** (roadmap W1, W2, W3, W5; specs on `codex/launcher-design`; decisions agreed with the
  user 2026-12-12: W1 reuses folder browsing with Ctrl+F to widen and no setting, W2's list is a section in `<`, the
  extensions updated in the same batch; one commit each). W4, W6, W7 and W8 come next.
  - **W3, plugin capabilities** (new `PluginContext.cs`, `PluginProtocol.cs`, `PluginHost.cs`, `PluginTests.cs`;
    `docs/plugins.md` › Capabilities): see Using it › Plugins. Plugins repository: browser extension and VS Code extension
    0.2.0 (`browser/`, `vscode/`).
  - **W1, Search inside this folder** (`ActionKits.ExplorerFront`, `ResultAction.BrowseFolder`, `MainWindow.Browse.cs`,
    `.Actions.cs`, `.Input.cs`, `.xaml` the crumb's ✕, `LauncherKeys.BrowseWiden` Ctrl+F, `FeatureCatalog` `file.inside`):
    see Using it › The window in front and Folder browsing. The brief's separate root chip in Files wasn't built: folder
    browsing already searches inside a folder with its sort, exclusions and the index's scoping by folder (`src` vs `src2`
    apart), and drops a late answer for another folder.
  - **W2, Recent windows** (new `FocusHistory.cs`, `SearchProviders.cs` `WindowSearchProvider`/`CommandSearchProvider`,
    `ProviderResult.ScopeSection`, `Search.cs`, `App.Composition.cs`, `App.xaml.cs`, `MainWindow.ShowScope`,
    `WindowActionSettings.RecentWindows`, Windows & preview page, `SettingsIndex.cs`, `FeatureCatalog` `window.recent`):
    see Using it › Recent windows. Process start times aren't compared (handle, process id and GlazeWM id are).
  - **W5, Combine duplicates** (new `Destinations.cs`, `ResultItem.Destination`/`IsOpenDestination`/`CombinedWith`/`AlsoIds`/
    `Is`, `ResultAction.CreditTo`, `Actions.Commit`, `Search.cs` `CombineDuplicates`, `Held`, `Alternative`,
    `SelectionTracker`, the tab, favorite, file and plugin providers, `SearchSettings.CombineDuplicates`, Search & ranking
    page, `SettingsIndex.cs`, `FeatureCatalog` `settings.combine`): see Using it › Combine duplicates.
  - **Help for the bar's window picker** (`FeatureCatalog` `bar.workspace`, `bar.process`; `JourneyTests.cs`): F1 finds
    "List a workspace's windows from the bar" and "Find the windows of a busy process" (roadmap W10, W11) and shows where
    to click; nothing runs.
- **Everyday language** (roadmap S1–S4, one commit each; decisions agreed 2026-12-12: the roadmap's fixture kept verbatim
  with test-side labels and a new `file.partial` feature, the everyday words on each catalog entry, the offer off by
  default and replacing "Try *…"):
  - **S1, the offline benchmark** (new `launcher.Tests\Fixtures\feature-queries.tsv`, `FeatureBenchmark.cs`,
    `FeatureBenchmarkTests.cs`; `HelpSearch.WordSearch` split out of `Rows`, no change): Tests › Feature-search benchmark.
    Baseline on `c87329b`: 34 of 180 dev and 0 of 36 holdout phrasings in Help's first three.
  - **The catalog finds a file by part of its path, and an app's location** (`FeatureCatalog.cs`): a new `file.partial`
    feature for GlazeIndex's partial-path search; `file.location` says it works for an app's program too.
  - **S2, Help understands everyday questions** (new `FeatureMatcher.cs`, `FeatureCatalog.cs` `Intent` and `I(...)` on
    every built-in feature, `HelpSearch.cs`, new `FeatureMatcherTests.cs`): Using it › F1 is Help. 180/180 dev first,
    25/36 holdout in the first three, 0.06 ms per question.
  - **S3, "How to…" in All** (new `FeatureOffers.cs`, `Search.cs` `Offer`, `ResultItem.FeatureOffer`/`IsHint`,
    `SelectionHold.cs`, `RankingActions.cs`, `MainWindow.Help.cs` `ShowOfferInHelp`, `.Actions.cs`, `.Input.cs`,
    `.Search.cs`, `SearchSettings.FeatureSuggestions`, the Search & ranking page, `SettingsIndex.cs`, a `settings.suggest`
    feature, `SearchPerfTests.cs` with offers on and off, new `FeatureOfferTests.cs`): Using it › "How to…" in All. Off by
    default.
  - **S4, whole-journey checks** (new `JourneyTests.cs`): the decision and what each remaining miss needs are in Tests ›
    Feature-search benchmark. Left: the live checks in the backlog (screen reader, narrow layouts, the human trial D5).
  - **After the live check** (`FeatureMatcher.cs`): `move window to other screen` showed "Try *…" because Move this window
    tied with Move a window to another monitor; a question that names a monitor or a workspace now costs a feature that
    only knows the other one 40 points, as the opposite direction does, and the matched words name a phrase once.
  - Deployed on the work PC (`0.1.0+096bbd9`) and checked live through the pipe and UI Automation with the offer on:
    `move window to other screen` and `send this window to the other screen` end in How to: Move a window to another
    monitor, `transfre this window to another workspace` in How to: Move this window; `make text bigger` (the Windows
    Text size page), `open downloads`, `co`, `outlook` and `cot` show the same rows as before with no offer; in Help
    (`help` over the pipe) the paraphrase, `move to monitor two` and `clipbaord history` put the right feature first. A
    snapshot showed the row and its footer. Smoke check passed.
- **Consistency and discovery** (the 2026-12-09 consistency audit's top 15 plus roadmap D1–D4, one commit each; decisions
  agreed with the user 2026-12-12):
  - **Stable action IDs, one glyph per verb, one confirm wording** (`ResultActions.cs` `ResultAction.Id`, new `Glyphs.cs`
    with `Glyphs` and `ConfirmText`, `ActionKits.cs`, `PluginSearchProvider.cs`, `MainWindow.Search.cs`,
    `ClipboardSearchProvider.cs`, `WindowsActionSearchProvider.cs`, `RankingActions.cs`, `PathSearchProvider.cs`,
    `SettingsPageSearchProvider.cs`): every kit action has an ID (`window.close`, `app.newWindow`, `path.copy`…), and the
    plugin built-in map, the `#` list's shared rows and the footer find actions by ID, not by title. All second-Enter
    texts read "Press ↵ again to …" (some said "Press Enter again"); the administrator shield is the same glyph everywhere.
    Test: every kit action has an ID.
  - **One key table** (new `LauncherKeys.cs`: `LauncherKeys`, `Chords`, `KeyBinding`; `MainWindow.Input.cs`, `KeyCatalog.cs`,
    `KeySearchProvider.cs`, `PluginHost.DeclaredShortcuts`, the footers in `MainWindow.Search.cs`, `.Actions.cs`,
    `.Browse.cs`, `Sections.cs`): `HandleKey` asks the table what a key does in the launcher's state, the Keys list (`!`,
    F1) is generated from the same table, and the footer's fixed parts ("Ctrl+Tab scope", "Esc close") come from it. So
    a key can't be handled without being listed, or listed without being handled. The list gained `??` (web search),
    `@N`, the path starts and ← in Ctrl+K, and each plugin's declared shortcuts ("VS Code: Close editor"). AltGr (Ctrl+Alt)
    still never moves the selection. Tests: every handled key is listed, the table's answers per state, plugin keys.
  - **Chords every kind shares, on keys that did nothing** (`LauncherKeys.cs` `Chords.WithShared`, `ResultAction.AlsoShortcut`,
    `SearchEngine.ActionsFor`, `ActionKits.ShellMenu`, `ClipboardSearchProvider.cs`, `MainWindow.Input.cs`): Ctrl+C copies
    the result's main text (its first copy row: path, URL, value, title, result) when no text is selected in the search
    box; Ctrl+Shift+E opens the file location; Ctrl+Shift+C opens the first shell in the folder; Ctrl+Shift+V pastes a
    clipboard entry as plain text. They come as a second chord on the action, so every existing chord works as before and
    the footer is unchanged; Ctrl+K rows show both, and the Keys list names them.
  - **Consistent shortcuts, a setting, off by default** (new `ActionContract.cs`, `Settings.cs` `ActionSettings`,
    `SettingsStore.cs`, `Search.cs`, Keys page, `SettingsIndex.cs`, `LauncherKeys.cs`, IDs in `FavoriteSearchProvider.cs`,
    `CalculatorSearchProvider.cs`, `OpenWith.cs`, `RankingActions.cs`): `actions.consistent` gives Ctrl+↵ one meaning
    (another one; Bring here on windows), Ctrl+Shift+↵ only "as administrator", the location and shell only their
    Ctrl+Shift chords, and the Ctrl+K list one order. Explorer tabs gained Open in new window; the calculator's paste also
    answers Ctrl+Shift+V. Tests: the chords per kind with it on, the order, plugins' own chords kept.
  - **Known folders have the folder actions** (`ActionKits.KnownFolder`, `FolderSearchProvider`): Downloads, Documents
    and the like had only "Open in File Explorer"; a real path now also has Open shell here › (Ctrl+↵, not on a network
    share), Open file location and Copy path, as indexed folders do. Shell-only folders keep the one row.
  - **The same capability on close siblings** (`ActionKits.Window`/`WindowState`/`WindowCopies`/`CopyName`,
    `SearchProviders.cs` `CommandSearchProvider`, `PathSearchProvider.cs` `EnvSearchProvider`, `Aliases.cs`,
    `App.Composition.cs`): window results have the `#` list's rows (Move to monitor ›, the toggles, Copy title, Copy exe
    path; the `#` list now reuses them); files have Copy name; environment variables and their folders take aliases
    (`env:` keys, an extended kind); GlazeWM commands show their key and have Copy command (one `KeyCatalogCache` shared
    with the Keys scope). New rows come after the existing ones, before Close and End task.
  - **`@N` for every kind that opens a window** (`ResultItem.LaunchTarget`, `Search.cs` `WithWorkspaceTarget`, new
    `Associations.cs`, `Actions.OpenOn` and a pending launch matched by any rule, `ActionKits.Tab`/`OpenOnWorkspace`, the
    providers for files, typed paths, known folders, shortcuts, favorites, Settings pages, env paths, browser and Explorer
    tabs; `MainWindow.Search.cs` footer): `@3 report.xlsx` and the like showed "No matches"; now they open there, with
    Shift to stay. Tabs move their window with `@N` and Ctrl+1–9 (+Shift stay). `@3` alone still shows just Go to
    workspace 3. Left out: commands, keys, calculator, clipboard, web search (a URL opens in the browser's existing
    window) and plugin items.
  - **Remove from Recent** (`Search.cs` `RemoveFromRecent`/`ResultItem.HomeList`, `UsageStore.ForgetRecent`, `Settings.cs`
    `home.hiddenRecent`, `SettingsStore.cs`, `FileSearchProvider.Recents`, Home screen page, `SettingsIndex.cs`): Ctrl+Delete
    (or Ctrl+K) on a home screen row of Recent or Recently opened takes it off; a mistaken or private file no longer stays
    for weeks. Ranking › Forget usage stays as the full reset.
  - **Pin to Home** (`Search.cs` `PinToHome`/`Unavailable`/`PinScore`, `Settings.cs` `home.pinned`/`HomePin`, `SettingsStore.cs`,
    `FavoriteSearchProvider.cs`, Home screen page "Unpin all", `SettingsIndex.cs`): any app, file, folder, favorite,
    shortcut, command, Settings page or env variable can be pinned on top of the home screen. The clipboard's Pin is now
    **Keep** / **Stop keeping** (same stored flag), so "pin" means only the home screen and Ranking's "Pin first for".
  - **Plugin parity, backward compatible** (`PluginProtocol.cs` `PluginAction.Detail`/`Shifted`, `PluginType.WindowActions`,
    `PluginSearchProvider.cs` `PluginActions.WindowBuiltins`, the "isn't answering" row; `docs/plugins.md`): the browser
    extension's tabs (a `url` item naming its window) get Bring window to this workspace and Move window to workspace ›
    (Ctrl+1–9) back, which they lost against the built-in tab rows; actions may give a `detail` and a Shift variant
    (`shifted`); a query search that keeps timing out says so in its scope. Old plugins work as before.
  - **One set of verbs** (`ActionKits.cs`, `Sections.cs`, `PluginSearchProvider.cs`): anything already open is "Switch to"
    (Switch to window, Switch to its window, Switch to tab; was Focus window, Focus open window), a known folder's Enter is
    Open like every other folder (was Open in File Explorer). The Windows chip and section are now **Open windows** (its
    "Show all" row too) and the Settings chip and section **Windows settings**, so "Windows" and "Settings" no longer mean
    three things (Windows actions, Windows Settings, launcher settings). Copy rows already read "Copy <thing>"; Remove is
    for lists, Delete for data. Section keys in settings.json are unchanged.
  - **Ranking consistency, without reranking** (`Search.cs`, `RankingTests.cs`): the provider priorities are pinned by a
    test and documented with why tabs win a tie (Using it › Sections), as is which providers keep letter-by-letter
    matches in All and the three tie-break orders. `search.openWindowsFirst` off now also applies to the home screen's
    Open windows and empty scope lists. The audit's coarse tab keys were already fixed (`RankKey` per page and path).
  - **Failures and empty scopes say so** (`FileSearchProvider.StatusRow`, `IndexStarter.StartNow`, `FolderBrowser.cs`,
    `Sections.cs` `ScopeChip.Empty`/`EmptyFooter`/`ActionsHint`, the footers in `MainWindow.Search.cs` and `.Actions.cs`):
    while GlazeIndex can't be reached, All and Files show "File search isn't running" where the files would be, and Enter
    starts it (whatever `fileIndex.autoStart` says); folder browsing's note no longer points at a developer doc; an empty
    Windows, Tabs, Files or Calculator scope says why and how to fill it, as Clipboard did; the footer counts the actions
    without a key; the action list's footer has one back hint.
  - **Settings that had no control** (`Settings.cs` `ShellSettings`, `SearchSettings.FileMinLetters`, `SettingsStore.cs`,
    `ActionKits.ShellMenu`/`PreferredShell`, `FileSearchProvider.MinLetters`, General and Files & folders pages,
    `SettingsIndex.cs`): `workspaceOrder` (General › Workspaces), a new `shell.default` (which shell comes first, so
    Ctrl+↵ and Ctrl+Shift+C open it) and a new `search.fileMinLetters` (3 by default). Not done: a "Recent memory"
    setting; the half-lives are kept per row in `ranking.db` by kind, and the backlog's "Tuning from the log" is to set them
    from data first.
  - **The feature catalog** (roadmap D1; new `FeatureCatalog.cs`, `LauncherKeys.ById`, `FeatureCatalogTests.cs`): about 50
    features in one table with stable ids (`window.move`, `file.extension`, `bar.timer`…), the words people use for them,
    today's syntax as examples, the key from the key table, and a route that only prepares a view (a scope with text, the
    `#` list or Ctrl+K at an action, a settings control, the Keys list, or steps for the bar). Plugin scopes join it from
    their chip. No UI yet: Help (D3) reads it. Tests check every key, control, scope and action it names exists.
  - **Every feature accounted for, and hints at the point of use** (roadmap D4; `FeatureCatalog.NotTopics`, a new
    "Find an app" feature, new `Hints.cs`, `HomeSettings.Hints`/`SeenHints`, `SettingsStore.cs`, the footer in
    `MainWindow.Search.cs`, `.Actions.cs`, `.Help.cs`, Home screen page): a test fails when a key or a Ctrl+K action
    family has neither a feature nor a written reason; the one-line hints are in Using it. Left from D4: the settings
    pages aren't checked one by one (each has its controls in `SettingsIndex`), and the first-run tip stays as it was
    (its F1 and Ctrl+K still retire it together).
  - **Searchable Help on F1** (roadmap D3; new `MainWindow.Help.cs` and `HelpSearch.cs`, `MainWindow.Input.cs`,
    `.Search.cs`, `.Actions.cs`, `.Scopes.cs`, `.xaml.cs`, `SettingsWindow.Find.cs` `ShowSetting`, `App.xaml.cs` `help` and
    `setting:<control>` commands, a `Help` command with the words `help`, `tips`, `shortcuts`, `KeysTip.cs`, the installer's
    two "F1 lists every key" lines): see Using it. F1 used to jump to Keys and clear the query; Keys is now Help's first
    row and `!` as before.
  - **This window, Actions and Help buttons** (roadmap D2; `MainWindow.xaml` `ChipButton` style, `ThisWindowButton`,
    `ActionsButton`, `HelpButton`; `MainWindow.Search.cs` `UpdateDiscoveryButtons`, `MainWindow.Actions.cs`,
    `MainWindow.Browse.cs`, `Sections.cs` `ActionsButtonText`, `home.discoveryButtons` on the Appearance page): see Using
    it. Not checked yet: the layout at 560/640/720 px and 100–150 % scaling with many plugin chips (by hand, `snapshot`).
  - **Open folder with ›** (`OpenWith.cs` `FolderMenu`/`FolderRows`/`FolderEditors`, `Settings.cs`
    `OpenWithRule.FolderExtension`, `ActionKits.FolderWith`, `PathSearchProvider.cs`, `ShortcutSearchProvider.cs`): indexed
    folders, known folders with a real path, Explorer tabs on this PC, local folder shortcuts and env folders list the
    user's apps for folders (an `openWith` rule with the file type `folder`) and the installed VS Code, Rider and Visual
    Studio. Without any: one muted row that says how to add one. The `#` list keeps Open folder in VS Code. Tests in
    `OpenWithTests.cs` and `SettingsTests.cs`.
- **Files in dependency and build folders rank lower** (`BuildFolderRule.cs` new, `FileSearchProvider.cs`, `Search.cs`
  `Ranked.CompareGroup`, `ResultItem.RankedLowerIn`/`WithRankNote`, `RankingActions.cs`, `SearchSettings.cs`,
  `SettingsStore.cs`, Search & ranking page, `SettingsIndex.cs`): on the live launcher `cot` sometimes made
  `…\node_modules\@mui\icons-material\Cottage.js` the top hit above the open GitHub Copilot window. Such file index
  results now come after everything else of their lead (pins and latches still win), also under Files; the folder's name,
  `in:`, a typed path, an alias or `sort:` keep them as usual. Setting `search.demoteBuildFolders` (on) and
  `search.buildFolders`. Tests in `RankingTests.cs` (top hit, Files order, the exceptions, off = old order, list cleaning).
- **R7 follow-up after the live check** (`Search.cs` `Alternative`/`MatchedWord`, `ResultItem.Running`,
  `BrowserTabSearchProvider.cs`, `PluginSearchProvider.cs`): on the live launcher the pair was the Edge tab "Copilot" and
  the consumer Copilot app that wasn't open, because "GitHub Copilot" didn't start with "Copilot"; at "cop" the window
  won through a latch (4 picks for "cop" in `ranking.db`) and the pair disappeared, since a word-start winner didn't
  qualify. Now the counterpart shares the word the text starts (or, for a looser match, the word holding its letters),
  running windows and apps come first, a winner flipped by the latch keeps the pair, and tab titles matched letter by
  letter stay in All like windows (`coilot`). Files rank as before.
- **Fixed the reproduced roadmap bugs R1–R7** (specs on the `codex/launcher-design` branch, `docs/roadmap/`), one commit
  each, each with a regression test that failed on the code before it. Release build 0 warnings; 1,558 launcher tests and
  51 GlazeIndex tests pass, clippy clean.
  - **R1 · A "Try *…" row no longer keeps Enter** (`SelectionHold.cs` `SelectionTracker`, `MainWindow.Search.cs`,
    `MainWindow.Input.cs`, `Search.cs`, new `FileQuery.cs`): only a real move (arrows, Tab, Page keys, a click, a restored
    row) keeps a row below the first; an automatic hint gives way to late real results; no hint in Files or for file
    filters, nor the footer's `* any order` there. TopHold's hard hold uses the same "moved" flag.
  - **R2 · Stale file rows** (`FileSearchProvider.cs`, `IndexClient.cs`): every delivered answer re-renders (empty and
    failed ones too); interim rows follow GlazeIndex's rule (every word in the path, one in the name) and none for
    filters; a new open or going below three letters asks again; indexing and unreachable answers are re-asked (after 1 s
    or the 15 s back-off, one delayed look) and the Files footer says so.
  - **R3 · File sort** (`indexer/src/api.rs` `effectiveSort`, `search.rs` `Request::effective_sort`; `FileQuery`,
    `FileSearchProvider`, `PathSearchProvider`, `Search.cs` `KeepSourceOrder`, `SearchProviders.cs` `SortedAt`): sorted file
    hits keep GlazeIndex's order in Files, All and folder-scoped searches; an older GlazeIndex is handled by the same rule
    in the launcher. A date sort shows the modified time; the Files footer names the sort.
  - **R4 · App window cycle** (`Actions.NextAppWindow`): a fixed ring by workspace number and window ID, so three windows
    on 11, 12 and 13 go 11 → 12 → 13 → 11 (it went 11 → 12 → 11).
  - **R5 · Page alias with the extension connected** (`PluginSearchProvider.cs`, `PluginHost.SupersedingPages`,
    `BrowserTabSearchProvider.AliasResults`, `App.Composition.cs`): the extension's tab rows answer `url:` aliases; the
    "not open" row depends on which rows can really show the page.
  - **R6 · Only actions that worked count** (`Actions.Run`/`RunWaiting`/`Commit`, `ActionOutcome` in `ResultActions.cs`,
    `MainWindow.Actions.cs`, the UAC-decline sites in `Actions.cs`, `WindowElevation.cs`, `WindowsSession.cs`, gone tabs in
    `BrowserTabSearchProvider.cs`): no scores, query pairs or pick-log rows for failures, cancellations or declines; a
    waited-for action counts after its follow-up. Not done from the brief: stable action IDs and taking paths and URLs
    out of the action log lines. Session-ending commands still save before running; their own pick may be lost.
  - **R7 · The other strong match stays second** (`Search.cs` `Alternative`, `TopHold.Alternative`,
    `SearchEngine.LastAlternativeId`): see Using it › Sections. On this code the spec's first case (no other candidates)
    already kept the tab second; the second (other windows and apps naming Copilot) and third (three other "Copilot" tabs)
    reproduced. The work PC's loss as early as `cop` wasn't reproduced here (the spec says the same).
  - Left from the briefs, unchanged: R2's per-request tokens beyond the open generation, R4's check that the window still
    exists at Enter, R5's private-session handling, R7's joined-extension and narrow-launcher checks (by hand).

### 2026-12-11
- **Matched path fragments with a leading slash.** Verified the exact reported query in live All and Files with the
  updated GlazeIndex. See [GlazeIndex backups](indexer.md#backups).
- **Found files by a pasted partial path.** GlazeIndex now checks the folder chain and matches an incomplete final
  name. Verified the same fragment in All and Files on the live launcher after updating the indexer. The backup is
  listed in [GlazeIndex backups](indexer.md#backups).
- **Matched Chrome and Explorer tabs by their displayed subtitles in All and Tabs.** `SearchProviders.cs`,
  `BrowserTabSearchProvider.cs`, `ExplorerTabSearchProvider.cs` and `PluginSearchProvider.cs` match and highlight the
  displayed app label, and push plugins also match their other subtitle text. The profile reader, browser plugin host
  integration and `MainWindow.xaml` add the Chrome profile name and badge using the existing extension connection.
  Deployed at home. All 1,461 launcher tests passed, and the full desktop smoke check passed on retry. Live checks found
  Chrome and Explorer tab rows in both All and Tabs and matched each Chrome profile's rendered badge to its local photo.

### 2026-12-09
- **Installed the browser plugin for Chrome at home.** The separate plugins repository fast-forwarded
  to `09f4104`. Its 23 browser and 25 VS Code tests passed. `browser/Register-Host.ps1 -Browser Chrome` registered the
  current user's copy of `GlazeBrowserHost.exe` for the extension's pinned ID. Chrome loaded the unpacked extension
  from the local plugins checkout, and the live launcher reported seven tab items through the relay.
- **Deployed the office launcher, supervisor and browser host at home.** The launcher Release build had zero warnings,
  and 1,452 tests passed. The test project reported `xUnit1031` in `TabCaptureTests.cs`. The supervisor and browser host
  builds and their 4 and 7 tests passed. The upgraded settings keep clipboard retention across restarts off.
- **Fixed false supervisor restarts.** On the home PC, Windows marked a hidden IME window hung while the main window
  was responsive. `supervisor/main.rs` now checks the main window. The corrected build passed the live smoke check
  with the same launcher process throughout. Settings search found the clipboard retention control, and repeated
  GlazeWM mode signals toggled the launcher once per press sequence.
- **Smarter result order: the launcher learns what you pick for what you type** (Stage 1 of the proposal agreed with the
  user; Using it › The order learns from what you pick). Usage moved from `usage.json` to `ranking.db` (SQLite, in memory
  while running, written in the background): half-lives by kind (apps 30 days, files 14, windows and tabs 2 with their app
  or site as a group), query → choice pairs with prefix weights, a bounded boost (cap 30, per-kind Kp, only inside a
  match tier), the latch after 3 identical picks, pins, rank credit (1 / 1.5), ties by usage, and `TopHold` (the top stays
  unless beaten by more than 3 points; late results can't take it after the arrows). Ctrl+K › Ranking › (why, pin, forget
  for the text, forget usage), a "why" tooltip on result rows, Settings › Search & ranking › "Learn from what I pick"
  (`search.learnFromPicks`, on) and "Reset learned ordering". A local pick log (hashed keys, 90 days / 50,000 rows; never
  clipboard, calculator or env) and `debug:ranking-report` for measuring. Windows, tabs, Explorer tabs and the browser
  extension's tabs got `RankKey` / `GroupKey`. The first start imports `usage.json` and leaves it as it was (so the
  previous build still runs on it). New files `RankingMath.cs`, `RankingDb.cs`, `RankingReport.cs`, `RankingActions.cs`;
  changed `UsageStore.cs`, `Search.cs`, `SelectionHold.cs`, `Actions.cs`, `MainWindow.Search.cs` / `.Actions.cs` / `.xaml`,
  the tab, window and plugin providers, the settings window and `SettingsIndex.cs`. Tests in `SmartRankingTests.cs`
  (`HousekeepingTests`' usage.json test replaced); `SearchPerfTests` has 600 learned pairs and showed no change. Stages 2
  and 3 (time of day, sequence, a learned blend) are backlog ideas, to decide on after a few weeks of the pick log.
- **The settings window has 15 smaller pages and a search box** (the user's request: more categories, and a search bar
  to filter and find settings). General and Search were split into General, Home screen, Appearance, Keys, Search &
  ranking, Windows & preview, Browser & tabs, Files & folders, Plugins and Accessibility; Open with, File index, Clipboard,
  Aliases and Present mode are unchanged. The XAML blocks moved as they were (no setting, label, `settings.json` key or
  default changed); each page has its own status line (`PageStatusFor`). New `SettingsIndex.cs`: the page list with
  `Resolve` (every old page key still opens a page; titles and other names too; other text after `settings:` is searched
  for), the table of every setting (control, keys, keywords) and the matching. New `SettingsWindow.Find.cs`: the "Search
  settings" box (Ctrl+F; focused on open unless a page was asked for), hits grouped by page with the match highlighted,
  Enter or a click opening the setting's page, focusing the setting and marking it for 2.5 s, Esc clearing. The smoke
  check expects the new page titles. Tests in `SettingsIndexTests.cs`. The search box, the results and the jump were
  checked live through the pipe and a snapshot only; the mouse and a screen reader are in the backlog's Check by hand.
- **Ctrl+↵ in the Ctrl+K list ran the highlighted row** (the user's Ctrl+↵ on a window's "Bring to this workspace" focused
  the window on its own workspace instead: the log showed `ran 'Focus window'`). `HandleEnter` ignored Ctrl in the list;
  it now asks the new pure `ResultAction.ForEnterInList`, which picks the level's action with the Enter chord (Ctrl+↵,
  Ctrl+Shift+↵; never a confirm action) and falls back to the highlighted row. A click in the list runs the clicked row
  even with Ctrl held (`MainWindow.Scopes.cs`). Ctrl+W already worked there; Ctrl+1…0 keep running numbered rows. Tests in
  `ActionTests.cs` and `WindowElevationTests.cs`.

### 2026-12-08
- **Alt+Space sometimes opened and closed the launcher at once** (the user saw nothing). GlazeWM 3.10.1 runs a keybinding
  on every key-down its low-level hook sees, auto-repeat included, and delivers them in bunches while busy, so one press
  could send the `glazelauncher-open` signal two or more times: 10 ms apart (13:11:34), ten in 0.37 s when held
  (13:26:11), or once more about 500 ms later (the repeat delay). The launcher subscribed once and toggled on each. New
  `SignalGate.cs` turns them into one toggle (see "Opening through GlazeWM"); `App.OnBindingModesChanged` stamps each
  signal's arrival and `MainWindow.OnGlazeSignal` asks the gate; the window's key-ups tell it the user let go. Tests in
  `GlazeSignalTests.cs` replay the logged sequences (double signal, held key, burst, deliberate second press, key held
  while closing). Deployed to the work PC (backup `<install>.before-toggle-debounce-20261208-133540`); signals fired over
  IPC 10 ms apart kept it open, and a burst after a pause closed it and kept it closed.
- **Smoke check** (`installer\diagnostics\Smoke-Check.ps1`, see installer/README.md): the launcher's part of the Check by
  hand list that a script can see now runs live through the pipe and UI Automation (queries for `=`, `??`, `>`, `$`, `%`,
  typed paths, `!`, `#` on its own test window, window rows and their Ctrl+K list, file results, `snapshot`, the settings
  window, the log's start lines, the browser host copy). Passed three runs in a row on the work PC. The calculator tests
  gained ordinary names with digits and operators that must get no pinned row (all pass). No launcher code changed.
- **Workspaces follow the monitors with a config without anchors too.** A GlazeWM config that binds each workspace with a
  literal number (`- { name: '11', bind_to_monitor: 0 }`, as on a PC set up by hand before the workspace manager) logged
  "GlazeWM config has no single '&group1_monitor' anchor" on every monitor change and never rebound its workspaces. The
  anchor form is unchanged; without all six anchors the manager now sets each group workspace's own number in place
  (block or flow style, comments and quoting kept; anchors on entries set, aliases only within their group), saves the
  file once as `config.yaml.before-workspace-bindings-<time>`, and logs a config it can't set once, saying what to change
  (`WorkspaceBindings.cs` new, `WorkspaceManager.cs`; `WorkspaceBindingsTests.cs`). The installer never writes such a
  config (it generates anchors, and updates keep the user's workspaces), so it needed no change.
- **Launcher backlog batch** (one commit each, with tests; 1,331 tests pass): the first-run tip (`home.keysTip`; no
  default `cheatSheetHotkey`, every candidate clashes, see Using it); present mode follows reduced motion (`Motion.cs`);
  Windows actions Open Recycle Bin, UEFI firmware settings (UAC) and Lock and turn off screen; the Ctrl+K filter keeps
  word starts (`navigation.wordStartActionFilter`); Choose an app… groups copies of one program and prefers Program Files,
  the user's programs and Windows; Open with › lists installed IDEs for `.sln` / `.slnx` (`openWithSolutionIdes`);
  malformed plugin messages tested, fixing five faults they found (see `PluginTests.cs` and the commit); web search `??`
  (`search.providers.webSearch`, `search.webSearchUrl`, Bing by default). Each new behaviour has a switch in the settings
  window. Not run live on purpose: the firmware restart and the lock. Deployed on the work PC and checked through the pipe:
  the tip on the home screen with the first recent row selected, `??rust lang`, `recycle bin` (Open Recycle Bin the top
  hit), `>uefi` and `lock and`.
- **Supervisor hardening** (`supervisor/main.rs`; backlog "Supervisor follow-ups"): launchers matched by full path, so a
  dev build elsewhere is no longer ended (it's waited for instead); "quit" only to a pipe server that is ours; after 10
  crashes in 10 minutes one notice and the supervisor exits. Unit tests for the crash timing and the path matching; the
  pipe's server check tried live against a running launcher. Not deployed (no supervisor runs on the work PC); left to
  check by hand (backlog).
- **Accessibility** (from an accessibility and usability review): UI Automation names for the search box, lists, rows and
  action rows (`Spoken` in the new `Accessibility.cs`, `ResultItem.AccessibleName`, `ActionRow.AccessibleName`); automation
  peers for the drawn `KeyHints` and `TrackedText`; a hidden polite live region that reads the count and selected row
  (`MainWindow.Accessibility.cs`, `SelectionAnnouncer`); new settings `accessibility.announceResults` (on) and
  `accessibility.reduceMotion` (off) with a General › Accessibility section; F1 opens Keys (listed in `InLauncher`); the
  Settings window names its fields from their labels (`AccessibleNames`), reads status lines, marks headings and makes
  "Edit settings.json ›" keyboard-reachable. Checked live over UI Automation; deployed. Left: a listen with Narrator or
  NVDA, the contrast and text-size items in the backlog.
### 2026-12-07
- **Polish series** (from a code review of the launcher): Win32 declarations in one place
  (`Native.cs` with `Native.Dwm`, `.Gdi`, `.Process`, `.Shell`; shared `TryExtendedFrame`, `Cloaked`, `MonitorDpi`,
  `IsKeyDown`, `CreateDib32`); `Background.Run` for work nobody awaits (failures logged by name, 18 places);
  `Log.Init` rolls a large log over instead of deleting it; `ClipboardRetry`; one table for scopes and sections
  (`Sections.cs`, persisted names unchanged, round-trip tests); the largest files split along their seams
  (`SearchSettings.cs`, `SettingsStore.cs`, `Matching.cs`, `ResultItem.cs`, `ActionKits.cs`, `PluginHost.Stdio.cs`,
  `ClipboardLegacyImport.cs`); `clipboard.maxSizeBytes` and `presentMode.scale` (computed values) no longer written to
  `settings.json` and dropped from it; test helpers (`TestData.Usage`, `Actions`, `Shell`, `Sta`, `ScopedEnv`),
  steadier timing tests and a `Category=Perf` trait; this file trimmed (change log, known issues, backups, the full
  settings sample). Left for later (backlog): `MainWindow.Actions` execution apart from the list UI, named steps in
  `App.Composition`, the calculator's parser and evaluator apart, shared line framing with the plugin connection.
- **The browser extension's host no longer locks the launcher's folder.** Edge kept the relay (`GlazeLauncher.exe` started
  as the native messaging host) running from the installed folder, so deploys had to rename the locked exe and dll. The host
  is now `GlazeBrowserHost.exe`, a small Rust relay (new `browser-host/`, about 190 KB, `cargo test`: the same messages,
  limits and back-off as the C# relay, with overlapped pipe I/O), deployed next to the launcher and run from a copy in
  `%LOCALAPPDATA%\GlazeLauncher\browser-host\`. New `BrowserHost.cs` refreshes the copy at launcher start (a running copy is
  renamed aside and deleted later) and moves a manifest that still names `GlazeLauncher.exe` to it; a browser starting
  the launcher through such a manifest gets the same and the launcher exits (the extension reconnects). Removed
  `BrowserBridge.cs` and its tests (`BrowserHostTests.cs` is new). Installer: the launcher component carries the host,
  setup copies it the same way and the manifest names the copy (`Setup.psm1` `Copy-BrowserHost`); the plugins
  repository's `Register-Host.ps1` does the same (`-HostExe`, `-LauncherExe` still accepted). Deployed on the work PC
  and checked live: the launcher's start copied the host and moved the manifest (`browser host: updated; manifest moved
  from the launcher to the host`), `Register-Host.ps1` re-registered it, reloading the extension in Edge ended the old
  relay and started `GlazeBrowserHost.exe` from `browser-host\` (the plugin reconnected within seconds, 4 tabs pushed, the
  `^` scope showing the extension's rows), and the installed folder then had nothing locked.
- Also: console apps show their open windows; plugin searches can join a built-in scope (tabs); browser extension support
  (tab pictures in the preview, the relay, superseding); power throttling off at start; tray-hidden apps listed again;
  screenshots of background tabs; favorites in Recent; background tab URLs from History; browser profiles per window and
  private windows; clipboard rich text, preview pane and paste as plain text; typed paths and environment variables
  (`%`); the window preview; provider order in All; actions on the window in front (`#`); Open another / Restart as
  administrator; aliases for every kind; the calculator (`=`); Windows Settings pages (`$`); query-mode plugins get the
  typed text; present mode and its display; clipboard history in SQLite (images, files, pins, a size limit); the loose
  mode made visible; fuzzier search (words in order, `*`, subtitles, speed).

### 2026-12-05
- Workspace moves for browser and Explorer tab results; more workspace actions for apps and windows; the focused-window
  border; the tray icon; air-gapped launcher packaging checked.

### 2026-12-04
- The office launcher and supervisor deployed at home; two bug fixes; window references' `titleSegment` and
  `titleSeparator`; the scope chip row scrolls; the plugin protocol and host.

### 2026-12-02
- Clipboard history; Windows actions; GlazeIndex review fixes (launcher side); review fixes (no freezes, robustness,
  smaller files); the launcher fits the screen it opens on.

### 2026-11-30
- The launcher starts GlazeIndex; the keyboard-shortcut cheat sheet (`!`), the Keys hotkey and Ctrl+J / N / P; shortcut
  folders; browser favorites; site icons; browser tabs v2; folders open in an Explorer tab; Explorer tabs as results; the
  tab badge; an English keyboard while open; opening through GlazeWM; Settings › General and Search; the test project.

### 2026-11-29
- The "Refined Steel" restyle; slot 0 (Alt+0, Alt+Shift+0, `@0`); `workspaceOrder`.

### 2026-11-28
- Open with › and the settings window; recently opened files and Exclude from the index; `^` for Tabs; sections, scope
  chips and prefixes; folder browsing (Ctrl+Shift+S reverses the sort); the shell submenu, numbered action rows and bold
  matches; terminals in a file's folder; ↑ ↓ and Tab wrap around; file and folder results from GlazeIndex; Run as
  administrator on apps; the window rescue after GlazeWM dies.

### 2026-11-27
- GlazeLauncher added: search providers with open windows first, transitions and match highlights, Store placeholders
  filtered, known folders and their icons, extension-free Chrome and Edge tabs, minimized windows restored and a bare
  `@N`, crash recovery, the workspace manager and its keys, GlazeSupervisor, result actions and the settings file, aliases.
