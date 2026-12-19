# Can I find it from the launcher?

Local source review and WPF check, 2026-12-19 · [Launcher guide](../launcher.md) · [Backlog](../backlog.md#launcher)

**Present mode now has a direct command.** In All or Commands, try `present`, `presentation`, `presenting mode`, `demo`, `show keys` or `screencast`. Enter does what the row says. Ctrl+K → Configure Present mode goes to the switch. F1 → `show keys` opens the setting without changing it. Deployed on the home PC on 2026-12-19.

**Update after the audit, 2026-12-19.** All, Commands, F1 and the Settings box now share [setting names](../../launcher/SettingLinks.cs). A single **Launcher settings › …** result opens the requested control for review. The `$` scope still searches Windows Settings and Control Panel. Both `turn off` and `turn on` were checked in the installed launcher.

## Tray coverage

| [Tray item](../../launcher/TrayIcon.cs) | Launcher route | Finding |
|---|---|---|
| Open launcher | Alt+Space by default | Already inside the launcher after opening it |
| Settings | Ctrl+, or `>launcher settings` | Direct |
| Keyboard shortcuts | `!` or F1 → Keyboard shortcuts | Typing `>shortcuts` opens Help, one step before the list |
| Present mode | `>present`, then Enter | Added in this change. The label follows the current session state |
| Quit GlazeLauncher | `>quit launcher` | Direct. A restart can affect session-only clipboard history |

## Settings inventory

I compared [the settings index](../../launcher/SettingsIndex.cs) with [the window](../../launcher/SettingsWindow.xaml), [command results](../../launcher/SearchProviders.cs), [clipboard commands](../../launcher/ClipboardSearchProvider.cs) and [Help routes](../../launcher/FeatureCatalog.cs). Each indexed item counts once, including controls that group several buttons or choices. All 99 fixed entries mapped to a page. The isolated Settings window built 116 unique entries after adding 17 provider rows. Connected plugins add entries at runtime.

The last column records the eight dedicated F1 destinations at audit time. A dash means there was no dedicated route on that page. The new query-specific links cover every page without expanding the empty Help list.

| Page | Fixed entries | What you can configure or do there | F1 target |
|---|---:|---|---|
| General | 3 | Launcher hotkey, GlazeWM signal, workspace numbering | — |
| Home screen | 9 | Recent, recently opened and open-window row counts, favorites, first-run tip, hints, show hints again, unpin all, restore hidden recent items | — |
| Appearance | 6 | Width, discovery buttons, focus border on/off, thickness, radius and color | Width |
| Keys | 5 | Shortcut-list hotkey, English input, navigation keys, action filtering, consistent shortcuts | Consistent shortcuts |
| Search & ranking | 13 | Sources and row counts, section order, open windows first, learning, diagnostics, reset, erase, older pins, combine duplicates, build-folder demotion and names, Help suggestions, web engine | Learning, combine duplicates, Help suggestions |
| Windows & preview | 13 | Front-window actions and home row, projects, recent windows and exact items, elevation and timeout, previews, clipboard previews, wrapping, tab captures, width and placement | — |
| Browser & tabs | 6 | Address matching, inferring URLs, site icons, favorite folders, detecting open favorites, review links | Favorite folders, review links |
| Files & folders | 5 | Explorer tabs, preferred shell, minimum letters, shortcut folders and badge | — |
| Open with | 7 | Rule list and order, name, executable, arguments, extensions, Enter behavior, solution editors | — |
| File index | 6 | Auto-start, drives, excluded folders, demoted names, root-only demotion, hidden files | — |
| Clipboard | 11 | History, retention across restart, image/file/rich capture, plain paste, size/count/age limits, app exclusions, ranged clears | — |
| Plugins | 1 | Installed plugins, enablement, rows and prefixes | — |
| Aliases | 2 | Allowed targets and alias list, including rename, remove and cleanup | — |
| Accessibility | 2 | Announce results, reduce motion | — |
| Present mode | 10 | On/off, display, position, size, idle timeout, line limit, keep until next key, Windows shortcuts, outcomes, click ripple | Present mode switch |

The [provider rows](../../launcher/SettingsWindow.Search.cs) cover apps, windows, browser tabs, favorites, Explorer tabs, known folders, file search, shortcut folders, typed paths, environment variables, commands, Windows actions, Windows Settings, calculator, keyboard shortcuts, web search and clipboard. The global **Edit settings.json** link sits outside that index.

### Where search already helps

- `>aliases` opens alias management. Ctrl+K edits individual aliases, home pins and ranking preferences. Bulk cleanup still lives in Settings.
- `>clear clipboard history` offers ranged clears with confirmation when clipboard history is enabled. Retention and capture options live under Settings.
- `#`, recent windows, projects and Open with expose workflows. Enabling those features and editing their defaults are separate tasks. A disabled feature can lose its most obvious search result.
- A folder’s Ctrl+K menu can change its index exclusion. **Re-index apps** refreshes the app catalog. **Refresh** on the File index page reads status. Neither rebuilds the file index.

## Search results before integrating settings

These are first results observed with the built-in Help catalog, all Help features available, and a fresh Settings window. No plugin sessions were attached. The examples are diagnostic probes, not a general accuracy estimate.

| Typed | First F1 result | First Settings search result | Intended destination |
|---|---|---|---|
| `present mode` | Present mode | Present mode switch | Correct after the fix |
| `show keys` | Present mode | Present mode switch | Correct after the fix. Settings previously put Home hints first |
| `turn off preview` | Part of a clipboard entry | Recent windows | Preview switch |
| `keep clipboard after restart` | Always on top | Keep after restart | Retention switch |
| `clear clipboard history` | Learning controls | Clipboard clear controls | Existing confirmed clipboard commands |
| `enable projects` | Save a project | No match | Projects switch |
| `disable tab search` | Find a tab | No match | Browser tabs provider |
| `open folders in tabs` | Resume a project | No match | Explorer folder behavior |
| `manage plugins` | No match | No match | Plugins page |
| `reduce motion` | No match | Reduce motion | Accessibility switch |
| `show hints again` | Result actions | Show hints again | Restore hints |

## Verification after integrating settings

A follow-up screenshot exposed a gap before the feature name had been typed. F1 returned only “Remove something from Recent” for `turn off`. F1 now lists switches, with enabled ones first for `turn off` and disabled ones first for `turn on`. The isolated WPF test narrowed 63 choices to 27, 7 and 4 as it typed `p`, `pre` and `preview`. Window preview stayed visible and Enter opened its setting.

The eight settings requests above, from `turn off preview` through `show hints again` except for clipboard clearing, now reach the intended controls. In a separate WPF host I checked Enter in All and F1, the first Settings hit and the page and control shown by the jump. `show hints again` was enabled with a dismissed hint and disabled on a fresh profile. F1 → `clear clipboard history` listed all three existing time ranges. No clear was executed.

All 1,943 tests passed, including [settings routing](../../launcher.Tests/SettingLinkTests.cs), partial names, switch states, disabled features and the original Help benchmark. Named plugin routes used synthetic statuses. Check them with a live plugin.

## Recommended order and status

1. **Implemented in source.** Ordinary search reuses [SettingsIndex](../../launcher/SettingsIndex.cs) IDs and [ShowSetting](../../launcher/SettingsWindow.Find.cs). The lookup runs without constructing a window and preserves ordinary app, file and tab matches.
2. **Implemented for the audit phrases.** “Find a tab” keeps the tab workflow. “Disable tab search” opens the provider switch. Clipboard clearing and retention have separate destinations.
3. **Add a short list of frequent reversible commands.** Try Show hints again, preview on/off and focus border on/off. Use one stable ID per command. Keep bulk unpin, deletion, ranking erase, privacy changes and plugin permissions behind their review or confirmation screens.
4. **Measure before adding more.** Keep these examples as regression cases. Collect new phrases from people unfamiliar with the launcher. Track correct destination, steps to reach it and interference with ordinary searches. Retain the previous [Help quality gates](8b42967/README.md).

## Earlier Present mode verification and limits

All 1,894 launcher tests passed. The command tests cover both states, stable identities, recent rows, disabled commands, partial typing, both action orders and a tray-state race. Settings and the command share ten search names.

A separate WPF host loaded the published DLL and exercised All, Commands, Enter and Ctrl+K. Its simulated receiver recorded `present:on`, `setting:PresentOn`, `present:off` in that order. This checked the UI and dispatch without enabling the system input hooks. The existing Present mode implementation, overlay and tray still need a joint live check. The isolated test left installed files and preferences unchanged.
