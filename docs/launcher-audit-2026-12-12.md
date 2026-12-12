# GlazeLauncher and Zebar usability audit

12 December 2026 · Reviewed the working tree at `2e1f23f`. No runtime or configuration changes.

For implementation, use the [ordered task briefs](roadmap/README.md). Start with [R1](roadmap/r1-selection.md).

**Start with the reliability of Enter and [feature discovery](#feature-discovery). Then teach the launcher which action you tend to choose for a particular kind of result.** Someone who has never found a useful action cannot teach the launcher that they prefer it.

## What to keep

- Keep one search box, visible scope chips, explicit aliases and Ctrl+K. Put new behavior where it helps a specific result. Avoid a new prefix or global shortcut for every feature.
- Keep the event-driven GlazeWM connection, shared collector and cached search. On this run the existing [synthetic benchmark](../launcher.Tests/SearchPerfTests.cs) measured median / p95 of **2.24 / 7.30 ms** for ordinary queries and **3.70 / 11.42 ms** for loose ones. It uses 5,900 synthetic items. Those timings exclude drawing, shell calls and waiting for real index or plugin replies.
- Keep the explicit distinction between **focus it there**, **bring it here** and **open another**. A prediction can surface a shortcut while the user retains control over where their windows go.

## Reproduced problems

The checks used synthetic snapshots, a fake browser plugin and a private test pipe in place of GlazeIndex. The frequency on a real desktop remains unknown. The checks for selection exercised the ranking and selection functions together, without driving WPF.

### 1. A search hint can keep Enter after files arrive

In Files, ask for `*.zip sort:modified` with an empty cache. The only initial row was **Try \*\*.zip sort:modified for a looser search**. I simulated two ZIP results arriving 40 ms into the 300 ms selection hold. Both real files rank above the hint, but the selection stays on the hint. At the next refresh three seconds later, it still qualifies as a selection below the first row. Enter changes the query. This can also affect ordinary two-word searches with one or two indexed results.

**Fix first.** Suppress the loose hint in Files where it cannot broaden GlazeIndex matching. In mixed results, distinguish an automatically selected hint from a result the user deliberately selected. Allow the first real match to replace the former. Preserve a concrete selected result and any explicitly moved selection. Test with 0, 1, 2 and 3 matches on both sides of 300 ms.

[Hint and ranking](../launcher/Search.cs#L368) · [Indexed match tiers](../launcher/FileSearchProvider.cs#L123) · [Selection](../launcher/MainWindow.Search.cs#L82) · [Hold](../launcher/SelectionHold.cs#L14)

### 2. File results can outlive the query that produced them

Search `rep` and return `C:\report\rep.txt`. Continue to `report`. The interim filter keeps the row because its parent matches. GlazeIndex requires a match in the name too and returns zero. The provider clears its cache but sends no change event, leaving the old result visible until another refresh. Going back to `re` and retyping `report` made no new request. An unavailable or still-building index can also leave the same query cached as empty.

**Fix.** Publish a changed result set even when it becomes empty. Treat unavailable, indexing and zero matches separately. Revalidate on a new launcher session or index generation, respect the client's retry delay, and avoid a new request on every render. Test deletion, an index restart and completion after a partial reply.

[Interim filter and completion](../launcher/FileSearchProvider.cs#L53) · [Index readiness](../launcher/IndexClient.cs#L139) · [Name requirement](../indexer/src/search.rs#L302)

### 3. Window cycling can miss the third window indefinitely

Give the same app one window each on 11, 12 and 13, in that stable order. Start focused on 11 and update focus after each choice. The app action produced **11 → 12 → 11 → 12 → 11 → 12**. Sorting the current workspace to the front on every press changes the order halfway through the cycle.

**Fix.** Use local preference for the first choice. Once a window of the app is focused, advance through a stable order of window IDs. Have preview, focus and move consult the same next target. Check closing a window mid-cycle, two windows on one workspace and a monitor disconnect.

[Next window](../launcher/Actions.cs#L107) · [App actions](../launcher/ActionKits.cs#L67) · [Preview](../launcher/WindowPreview.cs#L68)

### 4. A saved page alias can disappear when the extension connects

Save `qqzz` as a URL alias for an active Docs page. It found the tab before the simulated extension connected. With the extension publishing the same open page, `docs` still worked and `qqzz` returned no tab. The built-in row yields to the extension, the fallback thinks the page is already open, and the plugin looks for an alias keyed to its own item ID.

**Fix.** Resolve a saved page alias against exact extension URLs first, preserving profile identity. If several profiles have the page, offer the labeled choices. Only suppress a fallback if a usable matching row exists. Keep guessed history matches below verified ones. Test reconnect, missing profile coverage, a closed page and two profiles with the same URL. The existing process-wide suppression also affects a second profile without the extension.

[Suppression](../launcher/BrowserTabSearchProvider.cs#L106) · [Alias fallback](../launcher/BrowserTabSearchProvider.cs#L242) · [Plugin identity](../launcher/PluginSearchProvider.cs#L55)

### 5. Explicit file sorting can be undone

Return a larger, newer `Z.zip` before a smaller, older `A.zip`, both with relevance score zero. In Files, `*.zip`, `*.zip sort:size` and `*.zip sort:modified` all displayed **A before Z**. GlazeIndex sorts by a separate key. The launcher ranks again using relevance, usage and title.

**Fix.** Preserve the index order among file hits for an explicit sort and for filter-only size ordering. Show the active sort and relevant value. Keep ordinary relevance searches personalized. Test again with heavy prior use of the smaller file.

[Index ordering](../indexer/src/search.rs#L327) · [Reply fields](../indexer/src/api.rs#L175) · [Launcher comparison](../launcher/Search.cs#L377)

### 6. A failed action earns the same credit as a successful one

A simulated Open that threw an I/O error increased both global and workspace scores by one. The ordinary action path records usage before running. The wait-for-reply path already waits for a successful reply. A successful plugin reply can still precede the final focus step.

**Fix before more learning.** Track success, cancellation, failure and unknown outcome separately. Give confirmed failures and cancellations no credit. Where Windows only acknowledges dispatch, distinguish that from a confirmed focus. Keep the pre-exit save for session-ending commands. Never use a launch attempt alone to infer that someone prefers an elevated action.

[Action execution](../launcher/Actions.cs#L67) · [Session commands](../launcher/WindowsActionSearchProvider.cs#L136)

## Feature discovery

The best first change is a fixed **This window #** button beside the scrolling scopes. Pair it with a visible **Actions Ctrl+K** button for the selected result and **Help F1** that stays available after the first session. The names answer three different questions. What can I do with the window I came from? What can I do with the result I found? What else can this launcher do?

### Why even a returning user misses features

| User's goal | What the current UI exposes | What gets in the way |
|---|---|---|
| Move the window I just came from | `#` in Keys, the fallback footer and Settings → Windows & preview | [Chips](../launcher/MainWindow.Scopes.cs#L23) are generated from [search scopes](../launcher/Sections.cs#L25). [Typing #](../launcher/MainWindow.Search.cs#L21) opens an action list directly. Turning on the optional This window home row changes empty-box Enter. |
| Find something I forgot | A first-run tip, Keys `!` and F1 | [Using either F1 or Ctrl+K dismisses the common tip](../launcher/MainWindow.Input.cs#L119). Keys is late in the scrolling strip. [F1 clears the query](../launcher/MainWindow.Input.cs#L109) and exits nested views, so looking something up loses context. |
| Find a feature by its purpose | Keys searches shortcut descriptions, bindings and commands | Keys has zero rows in All by default. The [built-in catalog](../launcher/KeyCatalog.cs#L247) lists `#` and `*` but lacks dedicated entries for `??` web search, `@3` targeting, file filters and adding aliases. It lists built-in prefixes even for disabled features and misses plugin-specific scopes. |
| See what else a result can do | Selected-row Enter hint and Ctrl+K in the footer | The footer is drawn text. [Clicking the result](../launcher/MainWindow.Scopes.cs#L174) runs its default. A mouse user has no equivalent visible Actions button there. |
| Change the launcher or bar | `$` opens Windows settings, Ctrl+comma opens launcher settings, a gear in a Zebar popup opens bar settings | A user looking for “settings” has to identify which product owns a feature. Use explicit destination labels and include paths to bar settings and the timer in Help. |

**The footer fails even when the text exists.** A selected recent usually produces an [action footer](../launcher/MainWindow.Search.cs#L209) instead of the [prefix legend](../launcher/Sections.cs#L58). When that legend does appear, `# this window` follows all the scope prefixes. [Drawing stops](../launcher/SteelControls.cs#L219) at the first part that does not fit. With all built-in scopes on, web search enabled and no plugins, a WPF text measurement using the project fonts and spacing put the end of `# this window` at about 945 logical pixels at 100% and 919 at 150%. The default 720-wide launcher leaves at most 688 after margins. This is a layout calculation, not a screenshot. A test checking the footer string alone misses it.

### Ship in small steps

1. **Make the two action targets explicit.** Pin **This window #** outside the horizontal scroller and keep it separate from Ctrl+Tab. Use the existing captured window and [action builder](../launcher/MainWindow.Actions.cs#L56). Show the app name in the tooltip and accessible name. If there is no eligible window, explain why. Respect the feature switch. Keep **Actions Ctrl+K** adjacent to the selected result or fixed in the footer. Clicking either control opens a menu. Preserve the query, scope, selected row and scroll position on Back. Leave the default home selection alone.
2. **Let people search by task.** Keep `!` as the direct shortcut reference. Make Help a permanent, clickable entry and extend F1 with task examples and an obvious route to Keys. Allow `help`, `tips`, `shortcuts` in All and Commands. On a strong help match with no ordinary hits, offer one low-priority link. Keep ordinary results and Enter stable. F1 or Esc should restore exactly where help was opened, even inside Ctrl+K. Keep the guide reachable if the Keys provider is off.
3. **Teach at the moment of need.** Offer at most one useful example, such as **Find ZIP files · *.zip** on an empty Files view, **Browse inside · →** on a folder or **Bring here · Ctrl+Enter** on a remote window. After repeated manual choices show the available shortcut once. Retire hints individually and keep them searchable. Avoid random tips on every launch.

| Words someone might try | Where the help result leads | Shortcut taught |
|---|---|---|
| move current window, send this app | Open actions for the captured window with Move to workspace selected | `#`, then `3` for workspace 3 |
| find a website I left open | Open Tabs ready to search | `^` |
| search online | Prepare web search and wait for user input | `??` |
| call this app something shorter, nickname | Open Add alias for the selected compatible result, or explain how to select one | Ctrl+K → Add alias |
| open on another screen | Show a valid workspace example from the current monitor layout | `app @21` if workspace 21 exists |
| change bar layout, set a timer | Show the route through a Zebar popup or clock | Click a metric → gear, or clock → Timer |

Help examples should prepare the next step and leave execution to the user. Keep the existing GlazeWM run action explicit in Keys. Reuse scope, action, settings and connected-plugin metadata, adding a small list of task synonyms and examples where needed. Mark unavailable features with a reason or setup route. Use the same source for visible labels, keyboard hints and accessibility names. Add a coverage check so each new feature has a discoverable entry point.

### Test discovery without giving away the shortcut

Give a newcomer these goals without explaining prefixes. Ask them to move the current window, bring a remote window here, find an open browser page, give a folder a nickname, find ZIP files, and set a timer. Repeat with a returning user whose tip is gone. Record first attempt, time to find the feature, wrong turns and whether outside guidance was needed. Repeat a week later to check recall.

Check mouse-only, keyboard-only and screen reader paths at 560, 640 and 720 logical pixels with several plugins connected. Verify actual visibility, reachability and Back behavior, and that empty-box Enter still selects the same recent. The 206 relevant automated tests passed on review. They establish existing behavior. Real newcomer trials and live UI checks remain open.

## How to learn what the user wants

Today [usage](../launcher/UsageStore.cs#L11) halves every ten days. In typed search, the [boost](../launcher/Search.cs#L457) tops out at 12 global points plus 24 workspace points, roughly three recent uses in each. It only breaks ties after quality, title versus subtitle, prefix and open-window priority. By default, a comparable remote window always beats a local one. The score cannot learn around that preference.

The unit of learning matters. Built-in browser tabs share a key per browser, Explorer tabs share one key, and ordinary windows share a process key. Plugins can supply stable item IDs. Ctrl+K [filters by text and original order](../launcher/ActionFilter.cs#L20). Opening, focusing or bringing a result can all reinforce the same item. Some useful actions, including copying a path, deliberately skip item ranking.

### First experiment — remember the action

Suppose you usually open a terminal in a folder when coming from VS Code, but copy the folder path when coming from a browser. Show **Often used here · Open shell here** and its existing shortcut in the first case. In the second case suggest **Copy path**. Keep Enter and the order of the original actions fixed. Make the suggestion directly accessible in Ctrl+K with no extra submenu.

1. Give actions stable IDs independent of their labels. Count successful choices by result kind, foreground app and, when relevant, file extension. Start with a small allowlist of reversible actions. Keep action preferences separate from whether the item belongs in Recent.
2. As an initial trial, show one suggestion only after the same action wins at least four of the last five eligible choices across two sessions. Fall back to the result kind when context is sparse. Show nothing if the action is unavailable or already the obvious default.
3. Offer **Why this?**, **Forget this suggestion**, **Always use…** and a global pause/reset. Require an explicit choice to change a default. Never promote destructive, elevated, power, send or paste actions automatically.

### Next experiment — learn from corrections

If typing `rel` repeatedly produces Release Notes above Release Pipeline and the user moves down to the pipeline, that choice carries more information than pressing Enter on the first result. After repeated corrections, offer **Use rel for Release Pipeline on this workspace**. Accepting creates an editable scoped preference. A single accidental click changes nothing.

Start with session-only correction tracking for short, ordinary text queries and stable targets. Persist a readable shortcut only on acceptance. Keep explicit aliases and exact searches authoritative. Retain a preferred file as a candidate when it still exists and matches, even if it falls outside the index's first batch. Respect exclusions and disabled providers.

**Privacy and speed.** Keep counts local and bounded. Exclude private tabs, clipboard contents, environment values, web queries and arbitrary pasted text. Avoid logging a new trail of titles or URLs. Existing [action logs](../launcher/Actions.cs#L72) already include usage keys that can contain paths and favorite URLs. Redact these by default before adding diagnostics. Compute suggestions from memory when the launcher opens or the selection changes.

### A plugin experiment — stay with the task

Imagine reviewing a pull request in a browser. You press `#` and see **Focus local checkout**, **Open changed file in editor** and **Show build tab**. From that editor, `#` can offer **Back to review**. This saves remembering three different window titles and two workspace numbers.

Start with a single user-paired repository and browser project. Let the browser and editor report a project identifier and the current file or review ID when available. Resolve actions against already open targets. If two checkouts match, name the folder and branch in the picker. If no mapping exists, keep today's normal actions. No automatic checkout, navigation, or page content collection is needed.

The same principle has a smaller, local version. In Explorer, offer **Search inside this folder** in the existing `#` list. Reuse [the captured folder](../launcher/FrontWindow.cs#L121) and [GlazeIndex scoped search](../launcher/IndexClient.cs#L48). Keep the folder visible as a removable filter so a search for `config` can expand to the whole machine with one step.

## Other ideas worth building

| Priority | Interaction | Why it fits |
|---|---|---|
| 1 | **Return to what I was doing** shows the last few exact windows, editor documents and browser tabs used before an interruption. | Alt+D already returns to a workspace. A small in-memory list can return to the specific document even if both tasks share a workspace. Start with windows, then add reliable plugin activation events. Skip previews and launcher-induced focus changes. |
| 2 | **One result for one destination** shows a file that is already open in VS Code once, with **Focus editor**, **Open another way** and **Show in Explorer**. Do the same for a favorite and its open tab. | Match by verified path or URL and profile. Keep ambiguous copies distinct. Preserve source-specific actions and scoped lists. |
| 3 | **Resume a project** lets the user name a folder, editor workspace and a few browser pages. Show which are already open and offer **Open missing**. | Reuse existing instances. Preview any workspace moves, leave unrelated windows alone and make a second invocation safe. Start with manually saved groups. |
| 4 | **Zebar as a window picker** keeps a normal workspace click unchanged. A secondary action opens the launcher's window list filtered to that workspace. Show a count for repeated app icons. | The [icons](../zebar-cpu/src/workspace-apps.ts#L107) currently collapse all windows of one app. Reuse GlazeWM events. Add a location filter distinct from the existing `@N` destination. |
| 5 | **Go from a busy process to its window** offers compatible windows from a Zebar process row. | [Process rows](../zebar-cpu/src/process-history.tsx#L144) already have PIDs. Recheck identity on click. For browser subprocesses or ambiguous matches, offer an app-level list without claiming to know the responsible tab. |

One smaller Zebar check is worth doing first. On a narrow display, fill the strip with app icons and switch to the last workspace by keyboard. The [layout](../zebar-cpu/src/bar.css#L25) hides both scrollbars. Only the [metrics strip](../zebar-cpu/src/bar.tsx#L253) maps vertical wheel input to sideways scrolling. Verify that the displayed workspace stays visible and add edge cues and automatic reveal if needed. This is a source observation awaiting a live check.

## How to tell whether it helped

Run the new ranker invisibly first. For the same candidate list, compare where the chosen item would have appeared. Track aggregate first-choice rate, arrow presses, time to a successful action, and quick returns to correct a choice. Record how often the wanted item was missing entirely. Split file, window and tab results, since a missing candidate cannot be fixed by a higher score.

Then try one visible suggestion at a time. Measure whether it saves steps on repeated tasks without increasing corrections or p95 latency. A replay can estimate rank changes. Only a live trial can establish whether a different ordering actually saves time.

**Evidence.** The existing Release launcher suite passed 1,461 tests and the Zebar suite passed 26. Seven isolated characterization cases reproduced the behaviors above, including three sorting variants. The additional cases were temporary and assert current behavior. Convert them into regression tests for the desired behavior with each fix. No live desktop interaction, personal history analysis, installation, or review of the separate extension repository was performed.
