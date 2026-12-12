# D1 · Define the feature catalog and safe destinations

[Task order](README.md) · Depends on [R6](r6-action-outcome.md) · Area guides [launcher](../launcher.md)

**Deliverable.** A tested in-process catalog in `launcher/` and a coverage inventory. No UI or plugin protocol change. Start with the IDs in [the topic list](topics.md). Expose one immutable snapshot for each settings/plugin generation.

## Contract

A `FeatureDefinition` has an immutable lowercase dotted `Id`, short verb-led `Title`, `Summary`, `Category`, `Terms[]`, `Examples[]`, optional `ShortcutSource`, typed `Destination`, optional `ActionId`, `Availability(context)` and `Risk`. Keep IDs stable across wording changes. Use local resources or typed C# tables. Give examples a display string and a typed preparation route. No arbitrary command strings or evaluation.

| Field | Example |
|---|---|
| Id and category | `window.move` · Windows |
| Title and summary | Move this window · Choose a workspace for the window behind the launcher |
| Terms and example | send, transfer, desktop · `#3` |
| Destination | `FrontActions(move.workspace)` |
| Availability | Managed front window and a valid target |
| Risk | Changes layout, requires deliberate execution |

Routes are `Scope(scope, initialText)`, `FrontActions(actionId?)`, `ResultActions(actionId?)`, `LauncherSetting(controlId)`, `Keys(filter)`, and `Instructions(steps)`. Every route prepares a view. Only an ordinary subsequent user action may execute. Examples for elevated, destructive, private, clipboard, sending and power operations are instructions only. Recheck availability immediately before routing.

## Integration

Read `Sections.cs`, `SettingsIndex.cs`, `KeyCatalog.cs`, `ActionKits.cs`, `ResultActions.cs` and plugin declarations. Reuse real labels, enabled prefixes, IDs and chords. Add missing stable IDs to the actions referenced by the catalog without instantiating expensive submenus. Generate plugin IDs from declared plugin/search IDs, never instance order or item titles. Show a joined scope once. No network, shell, index, plugin query or folder enumeration while building or reading Help.

Return available, needs-context, disabled-with-setting, or disconnected-with-reason. Keep disabled topics explainable in Help. Suppress them in ordinary search. Never display an unavailable shortcut as active.

## Prove it

Table tests fail on duplicate IDs, missing routes, unknown setting/control IDs, empty examples, unaccounted built-in scopes or invalid action IDs. Verify switches and reconnects refresh exactly once, and clipboard, URL, title and path samples never enter the catalog. Missing optional plugins must leave built-ins usable.
