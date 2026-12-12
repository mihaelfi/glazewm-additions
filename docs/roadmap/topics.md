# Feature search targets

[Task order](README.md) · [Evaluation](s1-evaluation.md) · [Queries](queries.tsv)

These stable topic IDs label the intended feature for each question. The route describes what to show after an explicit choice. Examples illustrate today's syntax. Render the actual binding and availability at runtime. For a missing target, show how to select one. For an unavailable integration, explain setup. Opening a topic never executes the example against a live target.

| ID | Feature | Destination | Example or cue |
|---|---|---|---|
| `window.move` | Move this window | Front actions → Move to workspace | `#3` |
| `window.bring` | Bring an open window here | Window actions → Bring here | `Ctrl+Enter on a remote window` |
| `window.monitor` | Move to a monitor | Front actions → Move to monitor | `#monitor` |
| `window.top` | Keep a window on top | Front actions → Keep on top | `#top` |
| `window.float` | Float this window | Front actions → Toggle floating | `#float` |
| `window.fullscreen` | Toggle fullscreen | Front actions → Toggle fullscreen | `#full` |
| `window.switch` | Switch to an open window | Windows scope | `<` |
| `workspace.go` | Go to a workspace | All with target prepared | `@3` |
| `workspace.launch` | Open on a chosen workspace | All with valid app and target example | `app @3` |
| `workspace.sync` | Sync windows to monitors | Commands → Sync workspaces | `Ctrl+Alt+R` |
| `app.new` | Open another instance | App actions → Open new window | `Ctrl+Enter on a running app` |
| `app.location` | Find an installation folder | App actions → Open file location | `Ctrl+K` |
| `tab.find` | Find an open tab | Tabs scope | `^` |
| `tab.favorite` | Find a browser favorite | Tabs or Browser & tabs setup | `^` |
| `web.search` | Search the web | Files with second question mark prepared | `??` |
| `file.extension` | Filter files by type | Files with filter prepared | `?*.zip` |
| `file.path` | Find a file by partial path | Files scope | `?src/tools` |
| `file.browse` | Browse inside a folder | Select a folder then browse | `Right arrow` |
| `file.sort` | Sort file results | Files with sort example | `?*.zip sort:modified` |
| `file.shell` | Open a terminal in this folder | Folder actions → Open shell here | `Ctrl+K` |
| `file.copy` | Copy a path | File actions → Copy path | `Ctrl+K` |
| `file.handler` | Choose an app to open a file | File actions → Open with | `Ctrl+K` |
| `search.loose` | Search words in any order | All with loose query | `*` |
| `search.alias` | Give a result a nickname | Result actions → Add alias | `Ctrl+K` |
| `search.actions` | See actions for a result | Selected result actions | `Ctrl+K` |
| `clipboard.find` | Find something copied earlier | Clipboard scope or setup | `"` |
| `clipboard.plain` | Paste without formatting | Instructions for current plain-text setting | `Read the active chord` |
| `settings.launcher` | Change launcher settings | Launcher Settings | `Ctrl+,` |
| `settings.windows` | Find Windows settings | Windows settings scope | `$` |
| `settings.bar` | Customize the bar | Instructions for Zebar settings | `Metric → gear` |
| `bar.timer` | Set a timer | Instructions for Zebar clock | `Clock → Timer` |
| `bar.memory` | Inspect memory use | Instructions for RAM popup | `RAM → Processes` |
| `keys.find` | Find keyboard shortcuts | Keys reference | `!` |
| `present.keys` | Show shortcuts during a demo | Present mode settings | `Ctrl+,` |
| `calc.convert` | Calculate or convert units | Calculator scope | `=1.5GB in MB` |
| `env.find` | Find environment variables | Environment scope | `%` |
