# GlazeLauncher plugin protocol (version 1)

Status: **version 1, implemented** by GlazeLauncher's plugin host (2026-12-04; `launcher/Plugin*.cs`, see
[`launcher.md`](launcher.md)). A sample stdio plugin is in [`plugins/projects/`](plugins/projects/); real plugins live in
their own repository, [`mihaelfi/glazelauncher-plugins`](https://github.com/mihaelfi/glazelauncher-plugins) (first: the
VS Code extension).

A plugin is a program, or a part of another program, that gives GlazeLauncher results and does things with them. The
launcher doesn't need to know a plugin in advance: the plugin says what it can search, what kinds of results it returns,
and what can be done with each kind. Examples: a VS Code extension that lists the open tabs and recent folders, a script
that lists your projects, a note app that searches its notes.

This document is the contract. It is written for two readers: someone writing a plugin (in any language), and someone
working on the launcher's plugin host. Plugins live in their own repository; this one has the spec, the host and a small
sample plugin.

Contents: [Overview](#overview) · [Transport](#transport) · [Discovery](#discovery) · [Handshake](#handshake) ·
[Searches](#searches) · [Result types and actions](#result-types-and-actions) · [Built-in base types](#built-in-base-types) ·
[Items](#items) · [Push mode](#push-mode) · [Query mode](#query-mode) · [Invoke](#invoke) · [Other messages](#other-messages) ·
[Errors](#errors) · [Limits and timeouts](#limits-and-timeouts) · [Versioning](#versioning) · [Security and privacy](#security-and-privacy) ·
[Manifest folder (stdio plugins)](#manifest-folder-stdio-plugins) · [How results appear](#how-results-appear-in-the-launcher) ·
[Worked example: VS Code](#worked-example-vs-code) · [Minimal plugin](#minimal-plugin) · [Previews](#previews) ·
[Browser extension relay](#browser-extension-relay) · [Reserved for later](#reserved-for-later)

## Overview

```mermaid
flowchart LR
  subgraph Live["Live plugins (run inside another app)"]
    VS["VS Code extension"]
    N["Notes app"]
  end
  subgraph Folder["Manifest folder (scripts, CLI tools)"]
    M["plugins\\projects\\plugin.json"]
  end
  VS -- "connects to \\\\.\\pipe\\GlazeLauncher.Plugins" --> H["GlazeLauncher plugin host"]
  N -- "connects" --> H
  M -- "read and watched" --> H
  H -- "starts on demand, stdio" --> P["projects.ps1"]
  H --> S["One provider per plugin search: scope chip, section in All"]
```

- **Two ways in, one protocol.** A plugin that runs inside another app (an editor, a chat client) connects to the launcher's
  plugin pipe whenever it likes; its results disappear when it disconnects. A plugin that isn't a running app (a script, a
  CLI tool) is described by a manifest file in a folder; the launcher starts it when it's needed and talks to it over its
  stdin and stdout. Both speak the same messages.
- **The plugin declares, the launcher acts.** In the handshake the plugin lists its **searches** (each becomes a scope chip
  and a section in All), its **result types**, and the **actions** of each type.
- **Built-in base types.** A result type can extend one of the launcher's own: `path`, `url`, `window`, `text`. It then gets
  the launcher's actions for that base for free (for a path: Open, Open file location, Open with, Open shell here, Copy
  path...) as well as the plugin's own. A plugin that only returns paths needs no actions of its own at all.
- **Two search modes.** *Push*: the plugin sends its whole (small) list whenever it changes and the launcher searches it
  locally, so ranking is the same as everywhere else and typing costs no messages. *Query*: for large data, the launcher sends
  the query and the plugin answers within a time budget.
- **Invoke.** When the user runs one of the plugin's actions, the launcher sends `invoke` and the plugin does it.
- **The launcher never waits on a plugin.** Every request has a timeout, a slow plugin only makes its own section late, and
  a misbehaving plugin is disconnected.

Words used below: the **host** is the launcher's plugin host. A **connection** is one pipe client or one started process.
**Plugin id** names the plugin; one plugin can have several connections at once (one per VS Code window), called
**instances**.

## Transport

**JSON-RPC 2.0, one message per line (newline-delimited JSON), UTF-8.**

- Each message is one JSON object, serialized **without line breaks**, followed by `\n` (LF). The host also accepts `\r\n`.
  JSON escapes line breaks inside strings (`"a\nb"`), so a compact serializer never writes a raw newline inside a message.
- UTF-8 without a byte order mark. The host skips a BOM at the start of the stream.
- The same framing on the pipe and on stdio. A stdio plugin writes **only** protocol messages to stdout; diagnostics go to
  stderr (the host logs them) or the `log` notification.
- JSON-RPC 2.0 as specified (<https://www.jsonrpc.org/specification>): requests have `id`, notifications don't, responses have
  `result` or `error`. Batches (arrays) aren't used; the host answers a batch with one `-32600` error. Both sides may send
  requests. Ids are numbers or strings; each side picks its own.
- Unknown fields are ignored by both sides. An unknown request gets `-32601 Method not found`; an unknown notification is
  ignored.

**Why newline-delimited and not LSP's `Content-Length` headers:** a plugin is a one-liner in any language (`print(json.dumps(m),
flush=True)`, `ConvertTo-Json -Compress -Depth 10`, `JSON.stringify(m) + "\n"`), which matters for script plugins. The
launcher's other pipes (`GlazeLauncher`, GlazeIndex) are already line-based. LSP framing counts bytes, and getting the
UTF-8 byte count wrong (counting characters instead) is the most common LSP client bug. The cost: a plugin must not
pretty-print, and a message can't be streamed. Messages are small (a few hundred KB at most), so that's fine.

## Discovery

### Live plugins: the pipe

- Pipe: **`\\.\pipe\GlazeLauncher.Plugins`**, duplex, byte mode. Only the signed-in user's processes can open it, and
  network clients are refused (see [Security](#security-and-privacy)).
- The plugin is the client. It connects, sends `initialize` (see [Handshake](#handshake)), and keeps the connection open
  for as long as it has results to offer. Closing the connection removes its results at once.
- **When the launcher isn't running** the pipe doesn't exist (`ERROR_FILE_NOT_FOUND`), or all instances are busy
  (`ERROR_PIPE_BUSY`). The plugin retries: after 1 s, then doubling to at most 30 s, and from the start again after a
  connection ends. A plugin must not retry faster than once a second.
- **When the launcher quits or restarts** the connection breaks; the plugin reconnects with the same back-off and sends
  `initialize` again with its current state. The supervisor restarts a crashed launcher within seconds, so plugins come back
  without anyone noticing.
- The launcher's other pipe, `\\.\pipe\GlazeLauncher`, is for commands (`--show`, `snapshot`...). Plugins don't use it.

### Plugins that aren't running apps: the manifest folder

Described under [Manifest folder](#manifest-folder-stdio-plugins). The launcher reads
`%LOCALAPPDATA%\GlazeLauncher\plugins\` at start and watches it.

## Handshake

The plugin's first message is the `initialize` request. On the pipe it must arrive within **5 s** of connecting, or the host
closes the connection. A stdio plugin sends it as soon as it starts (it has 5 s too).

### `initialize` (plugin → launcher, request)

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{
  "protocolVersion": 1,
  "plugin": {
    "id": "vscode",
    "name": "VS Code",
    "version": "0.1.0",
    "icon": { "path": "C:\\Users\\me\\AppData\\Local\\Programs\\Microsoft VS Code\\Code.exe" },
    "instance": "glazewm-additions",
    "pid": 23116
  },
  "searches": [ ... ],
  "types": [ ... ],
  "urlSchemes": ["vscode"]
}}
```

| Field | Required | Meaning |
|---|---|---|
| `protocolVersion` | yes | The highest protocol version the plugin speaks (integer; this document is `1`). |
| `plugin.id` | yes | Stable id: 2–64 characters, lower case `a-z`, `0-9`, `.`, `-`, starting with a letter (`vscode`, `com.example.notes`). Settings, frecency and aliases are keyed by it, so never change it. |
| `plugin.name` | yes | Shown in Settings and as the default chip name. At most 40 characters. |
| `plugin.version` | no | The plugin's own version, shown in Settings and the log. |
| `plugin.icon` | no | An [icon](#icons): the badge on the corner of every result's icon (as the browser's icon on a tab row), and the icon in Settings. |
| `plugin.instance` | no | Names this connection when the same plugin can be connected several times at once (a VS Code window: its folder name). At most 80 characters. Shown in subtitles when more than one instance is connected. Default: none. |
| `plugin.pid` | no | The process that owns the plugin's windows, if any. Lets the host allow that process to take the foreground before an invoke (see [Invoke](#invoke)). |
| `searches` | yes* | What it can search: [Searches](#searches). At least one. *A stdio plugin may leave it out to use its manifest's. |
| `types` | no* | Its result types and their actions: [Result types](#result-types-and-actions). *Same rule as `searches`. |
| `urlSchemes` | no | Extra URL schemes the `url` base may open for this plugin's items (`vscode`, `obsidian`). `http`, `https` and `mailto` are always allowed. |
| `supersedes` | no | Built-in providers this plugin replaces for its own process, `plugin.pid` (needed). Only `"browserTabs"` so far: while this plugin is connected and switched on, the launcher's own Browser tabs rows for windows of that process are left out (the browser extension lists them itself, with every tab's URL). Anything else is ignored with a warning. Added 2026-12-07. |
| `capabilities` | no | Optional additions the plugin speaks, each with its version: `{"activeItem":1,"focusAck":1,"identity":1,"project":1}`. See [Capabilities](#capabilities). Added 2026-12-12. |
| `project` | no | With the `project` capability: `{"folders": ["C:\\src\\app"]}`, the folders its window has open. |

### The reply

```json
{"jsonrpc":"2.0","id":1,"result":{
  "protocolVersion": 1,
  "launcher": { "name": "GlazeLauncher", "version": "2026.12.4" },
  "enabled": true,
  "limits": { "maxItems": 5000, "maxMessageBytes": 8388608 }
}}
```

- `protocolVersion`: the version this connection uses from now on (the lower of the two sides' highest).
- `enabled`: `false` when the user has switched the plugin off in Settings. The connection stays open (so switching it back on
  is instant), but the host ignores `results/set` and sends no `search` or `invoke`. A disabled plugin should stop doing work
  for the launcher (watching tabs) until `setEnabled` says otherwise.
- `limits`: the host's [limits](#limits-and-timeouts), so a plugin can trim instead of being cut off.
- `capabilities`: only when the plugin sent `capabilities`: the ones this connection uses, each at the lower of the two
  versions (`{"activeItem":1,"identity":1}`). A capability missing here isn't used; a launcher from before 2026-12-12 sends
  no `capabilities` at all, so the plugin falls back to plain protocol 1.

If the declaration is invalid, the reply is an error and the host closes the connection. The error's `data` lists every
problem (`{"problems": ["searches[0].prefix: '>' is used by Commands", ...]}`); the same list is in the launcher's log and
in Settings › Plugins. Problems in a single search, type or action that can be dropped without breaking the rest (a prefix
already taken, an unknown shortcut) aren't errors: that part is dropped or ignored, and the reply lists them in
`result.warnings` (same form).

After a successful reply the plugin may push results. Nothing else is required: there's no `initialized` notification.

### Instances

A plugin may connect several times at once with the same `plugin.id` (each VS Code window runs its own extension host). The
host treats them as **one plugin with several instances**: one Settings switch, one chip and one All section per search,
holding the results of every instance. Each instance's items are its own (an item is identified by instance and item id),
and `invoke` goes to the instance that sent the item. The first connected instance's `name`, `icon`, searches and types are
used for the chips and Settings; each instance's own types are used for its own items.

A search declared `"shared": true` holds the same list in every instance (VS Code's recent folders are the same in every
window). The host then shows each item id once, from the instance that connected first, and falls back to the next one when
that instance disconnects.

## Searches

Each search becomes a provider in the launcher: a scope chip, an optional prefix, and a section in All.

```json
{
  "id": "tabs",
  "title": "VS Code tabs",
  "chip": "VS Code",
  "prefix": "{",
  "placeholder": "Search open VS Code tabs…",
  "mode": "push",
  "types": ["tab"],
  "sectionSize": 3,
  "refreshOnOpen": false,
  "shared": false
}
```

| Field | Required | Meaning |
|---|---|---|
| `id` | yes | Unique within the plugin, same rules as the plugin id. |
| `title` | yes | The section header in All and the search's name in Settings (`VS Code tabs`). At most 40 characters. |
| `chip` | no | The scope chip's text; default `title`. At most 16 characters. |
| `prefix` | no | One character that opens this search's scope when typed first in All (as `>` opens Commands). Must be printable, not a letter, digit or space, and not `@`, `\`, `:`, `%`, `~`, `/` (workspaces, typed paths and the `%` environment-variable scope), and not one of the launcher's own prefixes (`.` `<` `^` `?` `>` `!` `"` `;`, `#` for the window in front, `&` for Processes, and `*`, the loose-search prefix). The prefixes the launcher reserves for later built-ins (`=` `$` `_`) are refused too; `{` (PowerToys' VS Code workspaces) is open to plugins. If two plugins ask for the same one, the plugin whose id sorts first gets it and the other gets a warning. The user can change or clear it in Settings. |
| `placeholder` | no | The search box's text in this scope. Default `Search <title>…`. |
| `mode` | yes | `push` or `query`: see [Push mode](#push-mode) and [Query mode](#query-mode). |
| `types` | no | The types its items may have (local type ids or base types). Only for Settings and checks: an item of another type is dropped with a warning. Default: any type the plugin declared. |
| `sectionSize` | no | The plugin's suggested rows in All, 0–20, default 3. `0` keeps it out of All (prefix and chip only), as for Keys. The user's value in Settings wins. |
| `minQueryLength` | no | Query mode: no `search` is sent for shorter text (in All only; its own scope always asks). Default 2. |
| `refreshOnOpen` | no | Push mode: the host sends `refresh` for it when the launcher opens (see [Other messages](#other-messages)). For plugins that can't cheaply watch for changes. Default `false`. |
| `shared` | no | Every instance holds the same list (see [Instances](#instances)). Default `false`. |
| `scope` | no | Join a built-in scope instead of having a chip of its own: `"tabs"` (the `^` Tabs scope). The search's rows then show in that scope and its section in All (Browser tabs), follow that section's size, order and on/off switch, and rank like the launcher's own rows there; `chip`, `prefix` and `sectionSize` are ignored. Push searches only; another value, or a query search, keeps its own chip (with a warning). Combined with `supersedes: ["browserTabs"]` a browser's tab rows come from the plugin alone. Added 2026-12-07; a launcher without it shows the search under its own chip. |

At most 8 searches per plugin.

## Result types and actions

A result type says what an item is and what can be done with it. Type ids are local to the plugin (`tab`); logs and
Settings show them as `vscode.tab`. An item can also use a base type directly (`"type": "path"`) without declaring
anything: it then has exactly the launcher's actions for that base.

```json
{
  "id": "tab",
  "extends": "path",
  "default": "focus",
  "actions": [
    { "id": "focus", "title": "Focus tab", "glyph": "\uE8A7", "focusWindow": true, "glance": "Focus tab" },
    { "id": "close", "title": "Close tab", "glyph": "\uE711", "shortcut": "Ctrl+W", "closesLauncher": false, "countsAsUse": false }
  ],
  "builtins": ["path.openLocation", "path.terminal", "path.copyPath"]
}
```

| Field | Required | Meaning |
|---|---|---|
| `id` | yes | Unique within the plugin; same rules as the plugin id. Can't be a base type's name. |
| `extends` | no | A [base type](#built-in-base-types): `path`, `url`, `window` or `text`. Items then carry the base's fields and get its actions. |
| `actions` | no | The plugin's own actions for this type, in the order shown in Ctrl+K. At most 16. |
| `builtins` | no | Which of the base's actions to offer, in this order. Default: all of them, in the launcher's order. `[]` offers none. Ignored without `extends`. |
| `default` | no | The Enter action: one of this type's action ids or one of its offered built-in ids. Default: the first plugin action, else the base's default. |
| `windowActions` | no | `url` types only: an item whose `window` the launcher finds also gets Bring window to this workspace and Move window to workspace › (Ctrl+1–9, Shift stays), after everything else, whatever `builtins` lists. Default `true`; `false` leaves them out. |

**Order in Ctrl+K:** the default first, then the plugin's other actions in order, then the offered built-ins. An item with
no actions at all (no `extends`, no `actions`) is shown but Enter does nothing; the host warns once.

### Actions

| Field | Required | Meaning |
|---|---|---|
| `id` | yes | Unique within the type. Sent back in `invoke`. |
| `title` | yes | Shown in Ctrl+K. At most 60 characters. |
| `glyph` | no | A Segoe Fluent Icons character (`"\uE8A7"`). Default: a generic action glyph. |
| `shortcut` | no | Runs the action straight from the results list. One of `Ctrl+Enter`, `Shift+Enter`, `Ctrl+Shift+Enter`, `Ctrl+Delete`, `Ctrl+Backspace`, `Ctrl+<letter>` except the launcher's own `Ctrl+K`, `Ctrl+J`, `Ctrl+N`, `Ctrl+P`, `Ctrl+U` (and Ctrl+digits, Ctrl+Tab, Ctrl+, which aren't letters anyway). A plugin action's shortcut wins over a built-in's (the built-in then has none); an invalid one is ignored with a warning. |
| `confirm` | no | Needs a second Enter, like End task and Shut down: the row turns red and reads `confirmTitle`. Never runs from a shortcut on the results list. Default `false`. |
| `confirmTitle` | no | With `confirm`: what the armed row says. Default `Press ↵ again to <title, lower case>` (screen readers say "Enter"). |
| `destructive` | no | Shown in the danger colour. Default `false`. |
| `closesLauncher` | no | `true` (default): the launcher closes once the plugin confirms (see [Invoke](#invoke)). `false`: it stays open and the results refresh (Close tab). |
| `focusWindow` | no | After the plugin confirms, the launcher focuses the item's `window` (see [Items](#items)) the way it focuses any window: GlazeWM switches to its workspace first. For "show this in its app" actions. Default `false`. |
| `restoreFocus` | no | After closing, give the focus back to the window that was in front when the launcher opened (for actions that type into it). Default `false`. Ignored with `focusWindow`. |
| `countsAsUse` | no | Recording a use for frecency. Default `true`; `false` for actions like Close or Copy. |
| `glance` | no | What Enter does, said short, for the selected row's `↵ …` hint. Default: the title. |
| `detail` | no | Muted text after the title in Ctrl+K (what it acts on: "in its window", a path). At most 80 characters. |
| `shifted` | no | The id of another action of this type that Shift+Enter runs instead (and Shift added to this action's shortcut). It is invoked like any action (the `shift` flag in `invoke` is still sent). An id that isn't another action of the type is ignored with a warning. |

The action's shortcut, title and plugin name are also listed in the launcher's Keys list (`!`, F1) under "Inside the
launcher", as "Notes: Open note", while the plugin is connected and on.

## Built-in base types

Each base type has fields the item must carry, and actions the launcher already knows. The built-in actions run inside the
launcher; the plugin is never asked. They behave exactly like the same actions on the launcher's own results (see
`docs/launcher.md`, Result actions), so they follow the user's settings (Open with rules, `folders.openIn`, the shells).

### `path`: a file or folder

| Field | Required | Meaning |
|---|---|---|
| `path` | yes | A fully qualified local or UNC path (`C:\src\a.cs`, `\\server\share\x`). Not `\\?\` or `\\.\` device paths, not relative paths. |
| `isFolder` | no | `true` for a folder, `false` for a file. When missing, the launcher checks a local path when the item's actions are built (the selected row only); a network path is treated as a file. Only an item with `isFolder: true` can be browsed with →. |

| Built-in id | File | Folder |
|---|---|---|
| `path.open` | Open (or the user's Enter app from Open with) | Open (in Explorer, or a tab with `folders.openIn = tab`; Shift+Enter new window) |
| `path.openLocation` | Open file location (Ctrl+Enter) | Open file location |
| `path.openWith` | Open with › | (not offered) |
| `path.runAsAdmin` | Run as administrator (Ctrl+Shift+Enter; `.exe`, `.bat`, `.cmd`, `.com`, `.msi` only) | (not offered) |
| `path.terminal` | Open shell in its folder › | Open shell here › (Terminal Ctrl+Enter, as administrator Ctrl+Shift+Enter) |
| `path.copyPath` | Copy path | Copy path |

Default action: `path.open`. A folder item (`isFolder: true`) can also be **browsed** with → inside the launcher, like any
folder result. If the path doesn't exist, the built-ins are still offered; Open then shows the usual failure.

### `url`: a web page or app link

| Field | Required | Meaning |
|---|---|---|
| `url` | yes | An absolute URL. Its scheme must be `http`, `https`, `mailto`, or one the plugin listed in `urlSchemes`. Anything else (`file:`, `javascript:`, a scheme not listed) drops the url built-ins for that item, with a warning. Use `path` for files. |

| Built-in id | Action |
|---|---|
| `url.open` | Open (the default browser or the scheme's app) |
| `url.copy` | Copy URL |

Default action: `url.open`. An item that also names its `window` (a browser tab) gets the window's Bring window to this
workspace and Move window to workspace › too, as the launcher's own tab rows have (see `windowActions` above).

### `window`: a top-level window

| Field | Required | Meaning |
|---|---|---|
| `window` | yes | A [window reference](#window-references). |

| Built-in id | Action (for a window GlazeWM manages; the same as the launcher's own window results) |
|---|---|
| `window.focus` | Focus window (switches to its workspace; restores it if minimized) |
| `window.bringHere` | Bring to this workspace (Ctrl+Enter, when it's elsewhere) |
| `window.moveTo` | Move to workspace › (Ctrl+1–9, Ctrl+0) |
| `window.openLocation` | Open file location (its exe) |
| `window.runAsAdmin` | Open another as administrator (its exe and arguments; not for elevated, UWP or shell windows) |
| `window.restartAsAdmin` | Restart as administrator (Enter twice; UAC first, then the app closes and starts again elevated) |
| `window.close` | Close window (Ctrl+W) |
| `window.endTask` | End task (Enter twice) |

Default action: `window.focus`. A reference that matches no window drops the window built-ins for that item (it's still shown,
with the plugin's own actions). A window GlazeWM doesn't manage gets only Focus window (restored if minimized, then brought
to the front).

### `text`: a piece of text

| Field | Required | Meaning |
|---|---|---|
| `text` | yes | The text, at most 1,000,000 characters. |

| Built-in id | Action |
|---|---|
| `text.paste` | Paste (into the window that was in front when the launcher opened, as clipboard history does) |
| `text.copy` | Copy only (Shift+Enter) |

Default action: `text.paste`.

### Window references

Used by the `window` base and by any item's optional `window` field.

```json
{ "hwnd": 657402 }
{ "process": "Code.exe", "titleContains": "glazewm-additions" }
{ "pid": 23116, "titleContains": "glazewm-additions" }
{ "process": "Code.exe", "titleContains": "app - ", "titleSegment": "app", "titleSeparator": " - " }
```

| Field | Meaning |
|---|---|
| `hwnd` | The window's handle. Give it when you know it (a native plugin); an unknown handle matches nothing. |
| `pid` | The process id that owns the window. |
| `process` | The exe name, any case, with or without `.exe`. |
| `titleContains` | Text the title contains, any case. At most 260 characters. |
| `titleSegment` | The title split on `titleSeparator` must have a segment equal to this text (each segment trimmed, any case). At most 260 characters, trimmed; empty or blank is ignored. Added 2026-12-04. |
| `titleSeparator` | The separator for `titleSegment`, default `" - "`. Empty or longer than 16 characters means the default. Ignored without `titleSegment`. |

Every field given must match. The launcher looks among GlazeWM's windows first, then the other visible top-level windows,
and takes the first match in GlazeWM's order.
References are resolved when the item is shown and again before acting, so a stale reference never focuses the wrong window
for long.

**Telling similar titles apart.** `titleContains` is a substring, so `"app"` also matches a window whose folder is `my-app`.
`titleSegment` matches a whole part of the title: the last example above matches `main.ts - app - Visual Studio Code` and
`app - Visual Studio Code` (also with a `● ` unsaved marker or a profile part, `a.ts - app - Work - Visual Studio Code`),
but not `main.ts - my-app - Visual Studio Code`. Launchers from before 2026-12-04 ignore `titleSegment`, so also send a
`titleContains` your own window always matches (`"app - "`) as a fallback. Limits that remain: two windows with the same
folder name, and another window whose active editor's label is the folder name (`app - my-app - Visual Studio Code`), both
still match; use `hwnd` or `pid` where the app can tell them.

## Items

What a search returns: a list of items.

```json
{
  "id": "file:///c%3A/src/app/main.ts",
  "type": "tab",
  "title": "main.ts",
  "subtitle": "src\\app · glazewm-additions",
  "keywords": ["C:\\src\\app\\main.ts"],
  "icon": { "path": "C:\\src\\app\\main.ts" },
  "badge": "●",
  "path": "C:\\src\\app\\main.ts",
  "isFolder": false,
  "window": { "process": "Code.exe", "titleContains": "glazewm-additions" },
  "data": { "group": 1, "uri": "file:///c%3A/src/app/main.ts" }
}
```

| Field | Required | Meaning |
|---|---|---|
| `id` | yes | Stable and unique within the search (and the instance). At most 256 characters. Used for frecency, aliases and `invoke`. Don't put secrets in it: it's stored in `usage.json`. |
| `type` | yes | A type the plugin declared, or a base type. |
| `title` | yes | The row's main text; what the launcher matches. At most 300 characters; line breaks become spaces. |
| `subtitle` | no | The second line. At most 300 characters. Matched and highlighted for pushed items. When more than one instance is connected, the launcher includes the instance name or the browser's profile name. |
| `keywords` | no | More text to match (a path, a URL, tags): at most 8, 300 characters each. A keyword match ranks below a title match of the same quality and needs a substring or better (no loose subsequence). When a keyword matched, the subtitle shows it (as a browser tab's URL), or highlights it in place when the subtitle already contains it (2026-12-07). |
| `icon` | no | The row's [icon](#icons). Default: a `path` item's own file icon, else the plugin's icon, else a generic glyph. |
| `badge` | no | Short text at the right (`●` for unsaved). At most 12 characters. A `window` that resolves to a GlazeWM window shows its workspace chip (`ws 21`) instead. |
| `highlight` | no | Query mode: title ranges the plugin matched, as `[[start, length], ...]` in UTF-16 units, used when the launcher's own matcher finds nothing in the title. |
| `window` | no | A [window reference](#window-references) for the app the item lives in. It gives the row its workspace chip, ranks it with open windows, and is what `focusWindow` focuses. On a `window`-type item it's the window itself. |
| `actions` | no | Limits this item to some of its type's actions (plugin and built-in ids), keeping the type's order: a read-only tab without `close`. Can't add actions. |
| `data` | no | Any JSON (at most 4 KB serialized). The launcher doesn't read it; it's sent back in `invoke`. |
| `preview` | no | `{"capturedAt": <Unix ms> \| null, "front": bool}`: the plugin can send a picture of the item for the launcher's preview (see [Previews](#previews)). `capturedAt`: when its picture was taken, `null` when it has none yet but may take one when asked; a new value means a new picture. `front`: the item is what its `window` shows now (a browser's tab in front), so the live window preview is exact and no picture is asked for. Added 2026-12-07. |
| `profile` | no | With the `identity` [capability](#capabilities): an opaque key of the browser profile the page is open in (at most 64 characters; not the profile's name). |
| `private` | no | With the `identity` capability: `true` for an InPrivate or incognito item. Such an item is never remembered, paired or used as a destination. Default `false`. |
| *base fields* | per type | `path` / `isFolder`, `url`, `window`, `text`, as the type's base needs. An item missing its base's required field loses the built-ins (an untitled editor has no `path`), but keeps the plugin's actions. |

Strings are shown as plain text, never as markup. Invalid items (no `id`, no `title`, unknown `type`, a duplicate `id`) are
dropped one by one, counted, and logged once per message with the first few reasons; the rest of the list is used.

### Icons

```json
{ "path": "C:\\Program Files\\App\\app.exe" }
{ "glyph": "\uE8A5" }
```

`path`: a file whose shell icon is shown (an `.exe`, `.ico`, `.png`, a document, a folder), loaded in the background through
the launcher's icon cache. `glyph`: a Segoe Fluent Icons character. Anything else is ignored.

## Push mode

For lists that are small and live: open tabs, open documents, the current playlist. The plugin keeps the launcher's copy up
to date; the launcher matches and ranks it locally, exactly like its own providers.

### `results/set` (plugin → launcher, notification)

```json
{"jsonrpc":"2.0","method":"results/set","params":{"search":"tabs","items":[ ... ]}}
```

- Replaces the whole list of that search for this instance. Send it after `initialize` and whenever the list changes. An
  empty list clears it.
- **Coalesce changes**: send at most a few times a second (VS Code fires many tab events while a window opens; wait about
  100 ms after the last one). The host applies the latest list at most every 100 ms anyway and drops the ones in between.
- The order of `items` is the order an empty query shows them in the search's own scope (most recently used first, say). In
  All, an empty query (the home screen) shows a pushed item only under Recent, if the user used it before.
- Items above `limits.maxItems` (5,000) are cut off, with a warning in the log and in Settings.
- Sent for a `query` search, or before `initialize`'s reply, it's ignored with a warning.

### Matching pushed items

The title is matched with the launcher's own matcher (exact > prefix or whole word > word start > words in order >
initials > substring > words in any order (only for a loose `*` query) > subsequence). The displayed subtitle also matches,
with title matches first at the same quality. Extra keywords need a substring or better (words in order count). All
filters subtitle subsequences and keeps title subsequences for a loose `*` query. Frecency (the item's usage) and the `@N`
rules apply as for other results. Items with a `window` that resolves count as
open windows for "Open windows first".

## Query mode

For data that's too large to push: a note store, a code search, a remote service. The launcher asks, the plugin answers.

### `search` (launcher → plugin, request)

```json
{"jsonrpc":"2.0","id":17,"method":"search","params":{"search":"notes","query":"meeting","limit":20,"scope":"all"}}
```

- `query`: the text as typed, without the scope prefix and without an `@N` workspace token. Not lower-cased: the case is kept as typed (`GetUser`).
- `loose`: `true` when the user typed the loose prefix `*` first (`*base tfs`, "words in any order, anywhere"); `query`
  then comes without the `*`. Missing otherwise. Optional to honour: a plugin that ignores it answers as for the plain
  words. Added 2026-12-07 (version 1 still: unknown fields are ignored by both sides).
- `limit`: how many items the launcher can show: one more than the section size in All (2 more rows with `*`), 60 in the
  search's own scope.
- `scope`: `all` (the All scope) or `own` (the search's own chip).
- Sent on each change of the query, after a 60 ms pause in typing. In All only when the query has at least
  `minQueryLength` characters; in the search's own scope also for an empty query (the plugin may return a "recent" list, or
  nothing).
- When a newer query replaces it, the host sends `$/cancelRequest` for the old one (see [Other messages](#other-messages))
  and ignores its answer.

### The reply

```json
{"jsonrpc":"2.0","id":17,"result":{"items":[ ... ],"more":true}}
```

- `items`: the results in the plugin's order (best first). The launcher keeps this order within the search's own scope and
  its section. Against other providers (the top hit) every item counts as a substring match, scored by its place in the
  list. The launcher highlights its own title match; when it finds none, it uses the item's `highlight`.
- `more`: there are more results than `limit`; the section shows "Show more in …" (as files do).
- **No waiting:** the launcher never waits for an answer. Until it comes, the previous answer's items that still contain the
  text stay; when it arrives, the list is searched again in place (keeping the selection), as long as the query hasn't
  changed. After **3 s** the host gives up, sends `$/cancelRequest` and logs it. Five timeouts in a row mark the plugin "not
  answering" in Settings; it's still asked, but after a 300 ms pause in typing instead of 60 ms, until it answers again.

## Invoke

### `invoke` (launcher → plugin, request)

Sent when the user runs one of the plugin's own actions (never for a built-in).

```json
{"jsonrpc":"2.0","id":42,"method":"invoke","params":{
  "search": "tabs",
  "action": "focus",
  "item": { "id": "file:///c%3A/src/app/main.ts", "type": "tab", "data": { "group": 1, "uri": "file:///c%3A/src/app/main.ts" } },
  "modifiers": { "shift": false },
  "query": "main"
}}
```

- `item`: the item's `id`, `type`, `data`, and its base fields (`path`, `url`...) as the plugin sent them.
- `modifiers.shift`: the action was run with Shift held (Shift+Enter on a default action, or Shift with its shortcut). A
  plugin can treat it as a variant (open beside, open in a new window), or ignore it.
- `query`: the query at the time, for plugins that want it.

### What the launcher does around it

1. Before sending, it allows the plugin's process (`plugin.pid`, or the stdio process) to take the foreground
   (`AllowSetForegroundWindow`), so the plugin's app can bring its own window forward if it wants to.
2. Its row's hint says "working…" while it waits for the reply, for up to **1.5 s**. Esc (closing the launcher) stops
   waiting; the plugin still gets its request, and nothing else happens afterwards.
3. **Success** (`{"result": {}}`): with `closesLauncher` the launcher closes, then focuses the item's `window` if the action
   has `focusWindow` (or the reply's `focus`, below), or restores the previous window if it has `restoreFocus`. Without
   `closesLauncher` it stays open and rebuilds the results (push lists may have changed already).
4. **Error**: the launcher stays open and the row shows the error's `message` in the danger colour for 4 s (`VS Code: the tab
   was closed`), as an armed row does. Code `-32002` (item gone) also removes the item until the next `results/set`.
5. **No answer within 1.5 s**: the launcher behaves as on success (the plugin is probably busy doing it); a later error is
   logged.

The reply may name a window to focus, which overrides the item's:

```json
{"jsonrpc":"2.0","id":42,"result":{"focus":{"hwnd":657402}}}
```

Usage for frecency is recorded on success, unless the action has `countsAsUse: false`.

## Previews

With the window preview on (Settings › General), a selected row that stands for a window shows a live picture of that window
beside the launcher. A plugin item previews its `window`. When the item has a `preview` hint and isn't `front`, the launcher
asks the plugin for a picture of the item itself: a browser's background tab, which its window doesn't show.

### `preview` (launcher → plugin, request)

```json
{"jsonrpc":"2.0","id":51,"method":"preview","params":{
  "search": "tabs",
  "item": { "id": "1342", "type": "tab", "data": { "tab": 1342, "window": 7 } },
  "maxWidth": 640,
  "windowVisible": false
}}
```

- Sent when the row has been selected for the preview's usual delay (150 ms, 60 ms when another preview is up), for the
  instance that sent the item. Meanwhile the preview shows the item's window (with the note "Background tab: shows the tab
  in front"), or nothing when it has none.
- `maxWidth`: the widest picture the launcher will show, in pixels; a wider one is scaled down.
- `windowVisible`: the item's window is on screen now (its GlazeWM workspace is displayed and it isn't minimized). A plugin
  that takes pictures on demand should only do so then (a browser returns stale or no frames for hidden windows).
- When the selection moves on, the launcher sends `$/cancelRequest` and ignores the answer. It waits at most **3 s**.

The reply:

```json
{"jsonrpc":"2.0","id":51,"result":{"image":"data:image/jpeg;base64,/9j/4AAQ...","capturedAt":1765130000000}}
```

- `image`: a `data:image/jpeg;base64,` or `data:image/png;base64,` URL, at most 1 MB decoded and 4096 pixels on a side;
  anything else is ignored (and logged without its content). `null` (or `{}`) when there's no picture: the window preview
  stays.
- `capturedAt`: when it was taken (Unix ms); the preview's caption says "captured 3 min ago".
- The launcher keeps the pictures it showed in memory while it's open, at most 24, and drops them when it closes. Nothing
  is written to disk or the log.

## Other messages

| Method | Direction | Kind | Meaning |
|---|---|---|---|
| `refresh` | launcher → plugin | notification | `{"searches": ["projects"]}`: the launcher just opened; push a fresh list for this `refreshOnOpen` search. Sent once per opening for each such search (a stdio plugin that isn't running is started first). |
| `setEnabled` | launcher → plugin | notification | `{"enabled": false}`: the user switched the plugin off (or back on) in Settings. Off: stop work for the launcher. On: push your lists again. |
| `$/cancelRequest` | launcher → plugin | notification | `{"id": 17}`: the answer to that request isn't needed any more (as in LSP). The plugin may stop working on it and reply with error `-32800`, or not reply at all. |
| `log` | plugin → launcher | notification | `{"level": "info" \| "warn" \| "error", "message": "..."}`: written to `launcher.log` as `plugin vscode[glazewm-additions]: ...`. At most 20 lines a minute per connection; the rest are counted and summarized. |
| `shutdown` | launcher → plugin | request | Stdio only: finish up and reply `{}`; an `exit` notification follows. |
| `exit` | launcher → plugin | notification | Stdio: exit now. Pipe: sent when the launcher quits, just before it closes the connection (reconnect later as usual). |
| `item/activated` | plugin → launcher | notification | With `activeItem`: see [Capabilities](#capabilities). |
| `project/set` | plugin → launcher | notification | With `project`: `{"folders": [...]}`, replacing the folders from `initialize`. |

## Capabilities

Optional, versioned additions to protocol 1 (added 2026-12-12), negotiated one by one in `initialize`: the plugin lists
what it speaks, the reply lists what the launcher accepts, each at the lower version. Each works on its own. An old
plugin (no `capabilities`) and an old launcher (no `capabilities` in the reply) keep the protocol exactly as it was; a
capability the launcher doesn't know is left out silently, and a value that isn't a positive integer with a warning.

```json
→ {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":1,
     "capabilities":{"activeItem":1,"focusAck":1,"identity":1,"project":1},
     "project":{"folders":["C:\\src\\app"]}, "plugin":{...}, "searches":[...], "types":[...]}}
← {"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"capabilities":{"activeItem":1,"focusAck":1,"identity":1,"project":1}, ...}}
```

| Capability | What the plugin does | What the launcher does with it |
|---|---|---|
| `identity` | Its items' `url` and `path` are exact (the page's full URL, the file's full local path), with a `profile` key on pages and `private: true` on private items. The profile key is opaque: a random value the plugin keeps per browser profile, not the profile's name. | Tells duplicate destinations apart (a page open in two profiles, a file open in two editors) and pairs a tab with a favorite or an editor tab with a file. Raw profile keys stay in memory. Eligible tab ranking uses derived hashes as described below. |
| `activeItem` | Sends `item/activated` when the user brings one of its listed items to the front. | Recent windows remember that exact tab or document with the window it was in front of, and bring it back on Enter (launcher.md › Recent windows). |
| `focusAck` | Answers a focus request with how it ended: `{"outcome":"focused"}`, `"closed"` (the item is gone), `"refused"` (the app can't now; optional `message` for the user) or `"unknown"`. | `closed` and `refused` fail the action (nothing is counted as used; a closed item is hidden until the next list). Without the capability the field is ignored, as before. |
| `project` | Says which folders its window has open: `project` in `initialize`, then `project/set` when they change. | Matches the window to a local checkout (review links: Focus local checkout, Back to review), and offers and checks those folders as project members (launcher.md › Projects). Fully qualified local paths only, at most 32. |

**`item/activated`** (plugin → launcher, notification):

```json
{"jsonrpc":"2.0","method":"item/activated","params":{"version":1,"sequence":42,"search":"tabs","item":"t7",
  "window":"w2","profile":"p1","private":false,"cause":"user"}}
```

| Field | Required | Meaning |
|---|---|---|
| `version` | no | `1` (default). Another version is ignored. |
| `sequence` | yes | A number that grows with each notification on this connection. One not above the last accepted one is stale and ignored. |
| `search`, `item` | yes | The push search and the item id, as in its list. |
| `window` | no | The plugin's own id for the window the item is in (at most 64 characters). The launcher still resolves the item's `window` reference itself. |
| `profile` | no | The item's profile key; when both it and the item give one, they must be equal. |
| `private` | yes | `false` for an ordinary item. Missing or `true`: ignored (a source that can't tell is treated as private). |
| `cause` | no | `user` (the user switched to it), `launcher` (an `invoke` from the launcher did) or anything else (`other`: a script, a link). |

The launcher accepts it only for an item in the connection's current list. One that names an item not listed yet waits for
that search's next list, once, and is dropped otherwise. More than 20 a second per connection are dropped. A disconnect
forgets everything about the connection. The launcher never asks the plugin to focus something it doesn't list now.

Projects (launcher.md › Projects) also use what a browser extension's tabs already say (their `url`, window and the
window's profile) to offer pages and to tell whether a saved page is open; no new message. Adapters for other editors and
terminals: the plugins repository's `docs/adapters.md`.

## Errors

Standard JSON-RPC codes, plus the protocol's own:

| Code | Name | Meaning |
|---|---|---|
| -32700 | Parse error | A line that isn't valid JSON. The host never sends this for a plugin's line; it counts it (below). |
| -32600 | Invalid request | Not a JSON-RPC 2.0 message: a batch, or an `id` that is an object, array or boolean, or a `method` that isn't a string (answered with the message's id when it has a valid one, else `null`, and counted as a bad line). |
| -32601 | Method not found | |
| -32602 | Invalid params | `initialize` with an invalid declaration (`data.problems`), a `search` for an unknown search... |
| -32603 | Internal error | |
| -32800 | Request cancelled | Reply to a cancelled request (optional). |
| -32001 | Action failed | `invoke` couldn't be done; `message` is shown to the user, so write it for them, short ("The tab was closed"). |
| -32002 | Item gone | The item doesn't exist any more; the launcher hides it until the next list. |
| -32003 | Unsupported version | `initialize` with a `protocolVersion` the launcher can't speak; `data.supported` is `{"min": 1, "max": 1}`. |
| -32004 | Not now | The plugin can't do it at the moment (its app is busy, a modal dialog). Shown like -32001. |

**An error reply** fails the launcher's request whatever its shape: an `error` that isn't `null` counts even as a bare
string or with a `code` that isn't a number (then `-32603`). A second reply to the same request, or one to a request the
launcher no longer waits for, is ignored.

**A misbehaving plugin is disconnected, never trusted to recover on its own:** no `initialize` within 5 s; 10 lines that
aren't valid JSON or JSON-RPC within a minute; a line longer than `maxMessageBytes`; a declaration error. The disconnect
is logged with the reason and shown in Settings. A pipe plugin may reconnect (with its back-off); a stdio plugin is
restarted under the rules in [Manifest folder](#manifest-folder-stdio-plugins).

## Limits and timeouts

| What | Value |
|---|---|
| Message (line) size | 8 MiB (`maxMessageBytes`) |
| Items per push list | 5,000 (`maxItems`); per query reply: the request's `limit` (extra items are ignored) |
| Searches per plugin | 8 |
| Types per plugin | 32; actions per type 16 |
| Field lengths | As in each table above; longer strings are cut, not rejected |
| Plugin connections at once | 32 pipe connections (instances included) plus the stdio plugins |
| `initialize` | within 5 s of connecting or starting |
| Push lists applied | at most every 100 ms per search (the latest wins) |
| `search` | never waited for; late answers show until the query changes; cancelled after 3 s |
| `invoke` | the launcher waits up to 1.5 s for the reply |
| `shutdown` | 2 s, then `exit`, then the process is ended 2 s later |

## Versioning

- `protocolVersion` is one integer. This document is version **1**.
- **Additive changes don't change the version:** new optional fields, new methods, new base types, new built-in actions.
  Both sides ignore what they don't know, so an old plugin keeps working with a new launcher and the other way round. A plugin
  that names a built-in its launcher doesn't know (`builtins: ["path.compare"]`) gets a warning, not an error.
- **A breaking change raises the version.** The launcher then keeps speaking the old version for at least one release:
  `initialize` replies with the lower of the two versions, and only a plugin older than the launcher's oldest gets `-32003`.
- The plugin's own `version` is free-form and only shown.
- **Additions to version 1:** 2026-12-04, `titleSegment` and `titleSeparator` in [window references](#window-references).
  2026-12-07: the item's `preview` hint and the [`preview` request](#previews), `supersedes` in `initialize`, a search's
  `scope`, and the [browser extension relay](#browser-extension-relay). 2026-12-12: an action's `detail` and `shifted`, a
  type's `windowActions` (on by default: url items in a known window get the window's move actions), and plugins' declared
  shortcuts in the Keys list. A query search that keeps timing out shows a muted "isn't answering" row in its own scope.
  2026-12-12 (later): [capabilities](#capabilities) (`identity`, `activeItem`, `focusAck`, `project`), the items' `profile`
  and `private`, and the `item/activated` and `project/set` notifications.

## Security and privacy

- **Only the user's own processes can talk to the launcher.** The pipe's ACL allows only the current user's SID and denies
  network logons (the Network SID), so another user or another computer can't connect. A plugin runs
  with the user's rights anyway, so the protocol doesn't try to protect the user from their own plugins: installing a plugin
  means trusting it, like installing any program.
- **What the launcher does protect against is a plugin passing on hostile data** (a tab title from a web page, a note from a
  shared folder):
  - every string is shown as plain text;
  - built-in actions run only when the user picks them, never because a plugin says so;
  - `url` opens only `http`, `https`, `mailto` and the schemes the plugin declared (so a title can't smuggle in
    `ms-settings:`), and `path` accepts only fully qualified paths (no device paths);
  - `text.paste` types only on the user's Enter, into the window that was in front.
- **The launcher starts stdio plugins as the user, without a shell**, with the command and arguments from the manifest
  only (no string from a plugin message is ever part of a command line), passing only its stdin, stdout and stderr (the
  launcher's own handles aren't inheritable), and in a job object, so they end with the launcher, even when it's killed.
  Programs a plugin starts itself (an editor it opens) break away from the job and stay.
- **Local ranking.** Pushed lists live in memory. Ordinary picks can store
  `plugin:<plugin id>:<search id>:<item id>` in `ranking.db`. Eligible browser tabs use hashes of browser,
  profile and page or title, and a separate site hash. The raw profile key stays in memory. See
  [learning controls](launcher.md#settings-file) for query prefixes, diagnostics and erase. Explicit aliases
  and home pins are separate settings.
- **Private results.** Private items and tabs without a usable profile bypass ranking storage. An explicitly
  private item cannot be paired. Activations without privacy information are dropped.
- A plugin should keep private data out of item ids and should honour `setEnabled` (stop watching when it's off).

## Manifest folder (stdio plugins)

`%LOCALAPPDATA%\GlazeLauncher\plugins\` holds plugins that aren't running apps. Either form works:

```
plugins\
  projects\
    plugin.json        ← a folder per plugin, with its files next to it
    projects.ps1
  weather.json         ← or a single manifest file
```

The host reads every `plugins\*.json` and `plugins\*\plugin.json` at start, and watches the folder: an added, changed or
removed manifest is applied within a second (a changed one restarts its running process). A manifest with a JSON error is
logged and shown in Settings; the last good version of it stays in use.

```json
{
  "protocolVersion": 1,
  "plugin": { "id": "projects", "name": "Projects", "version": "1.0", "icon": { "glyph": "\uE8F1" } },
  "run": {
    "command": "pwsh.exe",
    "args": ["-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "projects.ps1"],
    "cwd": ".",
    "env": { "PROJECT_ROOTS": "C:\\src;D:\\work" },
    "lifetime": "onDemand",
    "idleSeconds": 300
  },
  "searches": [ { "id": "projects", "title": "Projects", "chip": "Projects", "prefix": "#", "mode": "push", "refreshOnOpen": true } ],
  "types": [ { "id": "project", "extends": "path" } ]
}
```

- `plugin`, `searches`, `types`, `urlSchemes`: as in `initialize`. They're in the file so the launcher can show the chip,
  the prefix and the Settings switch **before** the plugin has ever run. The process still sends `initialize`; it may leave
  out `searches` and `types` (the manifest's are used) or send its own (they replace the manifest's while it runs; the
  plugin id must match).
- `run.command`: an exe name (looked up on `PATH`) or a path; relative paths are relative to the manifest's folder.
  `run.args`: a list, passed as separate arguments (no shell, no splitting). `run.cwd`: default the manifest's folder.
  `run.env`: extra environment variables.
- `run.lifetime`:
  - `onDemand` (default): started the first time one of its searches is needed (its scope is opened; or, for a search with
    a section in All, the first query in All; or a `refreshOnOpen` search when the launcher opens). Stopped after
    `idleSeconds` (default 300, at least 30) without a request, with `shutdown` and `exit`.
  - `resident`: started with the launcher (and when switched on) and kept running; for plugins that watch something.
- **While it starts**, its searches show no results (no waiting). A push search's list appears when it arrives.
- **Crashes:** a process that exits unexpectedly is started again on the next need. Three unexpected exits within 10
  minutes stop it until the manifest changes or the user switches it off and on; Settings says so. Its stderr is logged
  (rate-limited like `log`).
- Plugin ids are one namespace: a manifest and a pipe connection with the same id are the same plugin (the pipe
  connection then counts as one more instance).

## How results appear in the launcher

In Present mode, the launcher describes plugin actions with fixed local captions. A default tab focus
can show “Switch tab”. The overlay receives a completion status after the reply and focus follow-up.
Plugin titles, messages, error details and arguments stay off the overlay. Private launcher view excludes
plugin results and plugin-specific Help rows. No protocol changes or plugin updates are required.

This part is the launcher's behaviour, not the protocol, and may evolve without a version change.

- **Chips:** each search of each enabled plugin gets a scope chip after the launcher's own (`All · Apps · … · Clipboard ·
  VS Code · Projects`), with its prefix if it has one. Ctrl+Tab cycles through them too. A search with no results yet
  still has its chip while its plugin is connected (or has a manifest).
- **All:** each search with a section size above 0 gets its own section after the launcher's sections, titled by its
  `title`, with "Show all N in …" (push) or "Show more in …" (query) leading to its scope. Its items can be the top hit.
  With an empty query (the home screen), a pushed item shows only under Recent, if it was used before; the search's own
  scope with nothing typed lists all of it in the plugin's order.
- **Settings › Search** lists every plugin that is connected (or was, since the launcher started), has a manifest or has an
  entry in `settings.json`, with its
  switch, state (`connected · 2 instances`, `running`, `not running`, `stopped after 3 crashes…`, `declaration error: …`,
  `not answering`), problems with its declaration, and per search its rows in All and its prefix. Settings are stored in
  `settings.json` under `plugins.<plugin id>`:

  ```json
  "plugins": {
    "vscode": { "enabled": true, "searches": { "tabs": { "sectionSize": 3, "prefix": "{" }, "recent": { "sectionSize": 2 } } }
  }
  ```

  A missing entry means the plugin's own defaults. A plugin seen for the first time is **on**. `"prefix": ""` means no
  prefix. While a plugin is off, its lists are dropped and it's told (`setEnabled`); when it's back on it pushes them again.
- **Frecency and aliases** work for plugin items through their usage key (`plugin:vscode:tabs:<item id>`). The launcher
  owns the aliases (in its `settings.json`); the protocol needs nothing for them, which is why the item `id` must stay
  stable. An alias finds an item only when the plugin offers it: always for a `list` search (the launcher has the items),
  for a `query` search only when the plugin returns the item for that text. A plugin search kept out of All (`sectionSize`
  0) isn't searched in All, so its aliases work only after its prefix.
- **Checking it:** `GlazeLauncher.exe` takes the pipe command `plugins` (sent to `\\.\pipe\GlazeLauncher`, as the other debug
  commands are), which writes every plugin's state, searches and item counts to `launcher.log`.

## Worked example: VS Code

A VS Code extension (in the separate plugins repository) offering open tabs and recent folders. Each VS Code window
runs its own extension host, so each window is one instance, named by its folder.
The offline installer packs it as `glazelauncher.vsix` and installs it where VS Code is found (`installer/README.md`).

### Declaration

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{
  "protocolVersion": 1,
  "plugin": { "id": "vscode", "name": "VS Code", "version": "0.1.0",
              "icon": { "path": "C:\\Users\\me\\AppData\\Local\\Programs\\Microsoft VS Code\\Code.exe" },
              "instance": "glazewm-additions", "pid": 23116 },
  "searches": [
    { "id": "tabs", "title": "VS Code tabs", "chip": "VS Code", "prefix": "{", "mode": "push",
      "types": ["tab"], "sectionSize": 3 },
    { "id": "recent", "title": "VS Code recent", "chip": "VS Code recent", "mode": "push",
      "types": ["folder", "file"], "sectionSize": 2, "shared": true }
  ],
  "types": [
    { "id": "tab", "extends": "path", "default": "focus",
      "actions": [
        { "id": "focus", "title": "Focus tab", "glyph": "\uE8A7", "focusWindow": true },
        { "id": "close", "title": "Close tab", "glyph": "\uE711", "shortcut": "Ctrl+W",
          "closesLauncher": false, "countsAsUse": false }
      ],
      "builtins": ["path.openLocation", "path.terminal", "path.copyPath"] },
    { "id": "folder", "extends": "path", "default": "open",
      "actions": [
        { "id": "open", "title": "Open in VS Code", "glyph": "\uE8DA", "focusWindow": false },
        { "id": "openNew", "title": "Open in new VS Code window", "glyph": "\uE8A7", "shortcut": "Shift+Enter" }
      ] },
    { "id": "file", "extends": "path", "default": "open",
      "actions": [ { "id": "open", "title": "Open in VS Code", "glyph": "\uE8DA" } ] }
  ]
}}
```

Notes:
- `tab` lists `builtins` so that Open with › and Run as administrator, which make little sense for an editor tab, aren't
  offered; Open file location (Ctrl+Enter) and Open shell in its folder are. Without `builtins` it would get all of them.
- `focus` has `focusWindow`: the extension makes the tab active (`vscode.window.showTextDocument(doc, { viewColumn,
  preserveFocus: false })`), replies, and the launcher focuses the VS Code window through GlazeWM, switching to its
  workspace if needed. The extension can't know its window handle, so the items carry a reference by process and title
  (VS Code's default window title contains the folder name).
- `recent` is `shared`: every window reports the same recent list (from VS Code's recently opened list), and the launcher
  shows each entry once. `folder` items also get all of the `path` built-ins, including → to browse the folder.
- A tab without a file (an untitled editor, a settings page) is sent without `path`: it keeps Focus tab and Close tab and
  has no path built-ins.

### Messages

The extension pushes its tabs after connecting and after tab changes (coalesced):

```json
{"jsonrpc":"2.0","method":"results/set","params":{"search":"tabs","items":[
  {"id":"g1:file:///c%3A/src/app/main.ts","type":"tab","title":"main.ts","subtitle":"src\\app","badge":"●",
   "keywords":["C:\\src\\app\\main.ts"],"path":"C:\\src\\app\\main.ts","isFolder":false,
   "window":{"process":"Code.exe","titleContains":"glazewm-additions"},
   "data":{"group":1,"uri":"file:///c%3A/src/app/main.ts"}},
  {"id":"g1:untitled:Untitled-1","type":"tab","title":"Untitled-1","subtitle":"unsaved",
   "window":{"process":"Code.exe","titleContains":"glazewm-additions"},
   "data":{"group":1,"uri":"untitled:Untitled-1"},"actions":["focus","close"]}
]}}
```

The user types `{main` and presses Enter on `main.ts`:

```json
→ {"jsonrpc":"2.0","id":7,"method":"invoke","params":{"search":"tabs","action":"focus","item":{"id":"g1:file:///c%3A/src/app/main.ts","type":"tab","path":"C:\\src\\app\\main.ts","isFolder":false,"data":{"group":1,"uri":"file:///c%3A/src/app/main.ts"}},"modifiers":{"shift":false},"query":"main"}}
← {"jsonrpc":"2.0","id":7,"result":{}}
```

The launcher closes and focuses the VS Code window on its workspace. Ctrl+Enter on the same row is the built-in Open file
location; the plugin isn't involved. Ctrl+W sends `invoke` with `"action":"close"`; the extension closes the tab, replies
`{}`, and pushes the shorter list; the launcher stays open and shows it.

If the tab was closed meanwhile:

```json
← {"jsonrpc":"2.0","id":7,"error":{"code":-32002,"message":"The tab was closed"}}
```

## Minimal plugin

A complete stdio plugin in PowerShell: it lists the folders under the roots in `PROJECT_ROOTS` as `project` items (a `path`
type, so it needs no actions of its own: Enter opens the folder, → browses it, Ctrl+Enter opens a terminal there) and adds
one action of its own, Open in VS Code. It's in this repository as [`plugins/projects/`](plugins/projects/) (`plugin.json`, the
manifest from [Manifest folder](#manifest-folder-stdio-plugins) with the `code` action below in its `types`, and
`projects.ps1`); the launcher's tests run it. To use it, copy the folder to `%LOCALAPPDATA%\GlazeLauncher\plugins\projects\`
and set `PROJECT_ROOTS` in its `plugin.json`; type `#` in the launcher.

```json
"types": [ { "id": "project", "extends": "path", "actions": [
  { "id": "code", "title": "Open in VS Code", "glyph": "\uE943", "shortcut": "Ctrl+E" } ] } ]
```

```powershell
# projects.ps1: a GlazeLauncher plugin over stdio (protocol 1). One JSON message per line.
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::InputEncoding = $utf8; [Console]::OutputEncoding = $utf8

function Send($message) {
    $message.jsonrpc = '2.0'
    [Console]::Out.WriteLine(($message | ConvertTo-Json -Compress -Depth 20))
    [Console]::Out.Flush()
}

function Push-Projects {
    $items = foreach ($root in ($env:PROJECT_ROOTS -split ';' | Where-Object { $_ -and (Test-Path -LiteralPath $_) })) {
        foreach ($dir in Get-ChildItem -LiteralPath $root -Directory) {
            @{ id = $dir.FullName.ToLowerInvariant(); type = 'project'; title = $dir.Name; subtitle = $root
               path = $dir.FullName; isFolder = $true; keywords = @($dir.FullName) }
        }
    }
    Send @{ method = 'results/set'; params = @{ search = 'projects'; items = @($items) } }
}

Send @{ id = 1; method = 'initialize'; params = @{ protocolVersion = 1; plugin = @{ id = 'projects'; name = 'Projects' } } }

while ($null -ne ($line = [Console]::In.ReadLine())) {
    if (-not $line.Trim()) { continue }
    $message = $line | ConvertFrom-Json
    switch ($message.method) {
        $null      { if ($message.id -eq 1 -and $message.result.enabled) { Push-Projects } }  # initialize's reply
        'refresh'  { Push-Projects }
        'setEnabled' { if ($message.params.enabled) { Push-Projects } }
        'invoke'   {
            if ($message.params.action -eq 'code') {
                Start-Process -FilePath 'code' -ArgumentList "`"$($message.params.item.path)`"" -WindowStyle Hidden
                Send @{ id = $message.id; result = @{} }
            } else {
                Send @{ id = $message.id; error = @{ code = -32602; message = "Unknown action $($message.params.action)" } }
            }
        }
        'shutdown' { Send @{ id = $message.id; result = @{} } }
        'exit'     { exit 0 }
        default    { if ($null -ne $message.id) { Send @{ id = $message.id; error = @{ code = -32601; message = 'Method not found' } } } }
    }
}
```

A live plugin is the same loop on a pipe instead of stdin and stdout. In Node.js (a VS Code extension), the connection
part is:

```js
const net = require('net'), readline = require('readline');
function connect(onMessage, delay = 1000) {
  const socket = net.connect('\\\\.\\pipe\\GlazeLauncher.Plugins');
  const send = m => socket.write(JSON.stringify({ jsonrpc: '2.0', ...m }) + '\n');
  socket.on('connect', () => { delay = 1000; send({ id: 1, method: 'initialize', params: declaration() }); });
  readline.createInterface({ input: socket }).on('line', l => { if (l.trim()) onMessage(JSON.parse(l), send); });
  socket.on('error', () => {});                       // 'close' follows
  socket.on('close', () => setTimeout(() => connect(onMessage, Math.min(delay * 2, 30000)), delay));
}
```

## Browser extension relay

Extension 0.3.0 shares ID `lhenimkiipbjidggiclmannedelekbgd` across Chrome and Edge.
The plugins checkout pins the public key and registers the matching origin. The installer checks
the signed package against the unpacked files. See the [migration and office tests](audits/standalone-installer/office-browser-check.md).

A browser extension can't open a named pipe; it can only talk to a **native messaging host**, a program the browser starts
and talks to over stdin and stdout (each message a 4-byte little-endian length and UTF-8 JSON). `GlazeBrowserHost.exe`
(repository folder `browser-host/`, a small Rust program deployed next to the launcher) is that host: started with the
extension's origin as its first argument (`chrome-extension://<id>/`), it relays between the browser and the plugin pipe
and does nothing else. The extension is the plugin and speaks this protocol unchanged, with two notifications from the
relay itself:

| Method | Meaning |
|---|---|
| `$/bridge/connected` | `{"browserPid": 5120, "browserExe": "C:\\...\\msedge.exe"}`: the relay reached the launcher's pipe. Send `initialize` now (as on any new connection). `browserPid` is the browser's main process (the relay's parent, past `cmd.exe`), for `plugin.pid` and window references. |
| `$/bridge/disconnected` | The launcher went away. The relay retries (1 s, doubling to 30 s) and sends `$/bridge/connected` again. |

The relay lives as long as the browser keeps the port open. Messages the extension sends while disconnected are dropped, and
a launcher message larger than the browser's 1 MB limit is dropped (so keep previews small). The host is registered per user
(`HKCU\Software\Microsoft\Edge\NativeMessagingHosts\com.glazelauncher.browser` and the same under `Google\Chrome`), with a
manifest (`%LOCALAPPDATA%\GlazeLauncher\browser\com.glazelauncher.browser.json`) whose `allowed_origins` lists the
extension's pinned id and whose `path` is a copy of the host in `%LOCALAPPDATA%\GlazeLauncher\browser-host\`: the browser
keeps the host running while the port is open, and a host run from the launcher's folder would lock it against updates. The
launcher refreshes that copy at each start (`BrowserHost.cs`; a running copy is renamed aside and deleted later) and moves a
manifest from an older build, which named `GlazeLauncher.exe` itself, to the copy; an older registration that still starts
the launcher makes it do that and exit, and the extension reconnects to the new host. The extension itself is in the plugins
repository (`browser/`, with `Register-Host.ps1`).

## Change log

### 2026-12-19
- Rotated the public identity in the plugins repo (`browser/extension/manifest.json`, `package.json`,
  `Register-Host.ps1`, README and `test/identity.test.js`). The 27 browser tests passed. Separate
  Chrome for Testing and Edge profiles connected to the live launcher with 0.3.0. At home, both
  regular Chrome profiles use this checkout. The host temporarily accepts both IDs. The original
  manifest backup ends in `.before-key-rotation-20261219-202407`. After both profiles migrate,
  re-register for Chrome only to retire the old origin. A rollback copy of the previous extension
  and registration script is in `installer/out/browser-0.2.0-rollback.zip`. No plugin protocol changes.
- `PluginSearchProvider.cs` identifies the default tab focus action locally for Present mode.
  `MainWindow.Actions.cs` reports completion against the original invocation. Check a real refusal
  and focus follow-up during a demo. The updated launcher is live at home. See [launcher backups](launcher.md#backups).
- `PluginHost` and `PluginSearchProvider` exclude private pages from alias matching and ranking, and isolate eligible
  tab preferences by profile. Protocol v1 is unchanged. Fake extension checked locally. Real office profiles remain
  unverified. No deployed plugin changes or backups.

## Reserved for later

Not in version 1; noted so the names stay free and the design leaves room:

- **Text-entry actions** (`"input": {"placeholder": "New name"}`): the launcher opens a text field, as Add alias… does, and
  sends the text in `invoke`.
- **Submenus** in plugin actions (an action with `children`), and actions that return items to show next (drill-down).
- **More base types:** `command` (a GlazeWM command string), `app` (an AppsFolder id), `contact`, `image` (preview).
- **Icons as data** (`{"data": "data:image/png;base64,..."}`) and per-item `sourceIcon`.
- **Home-screen sections** from a plugin (`"home": true` on a search).
- **Plugin settings pages** (a plugin describing its own options for Settings).
