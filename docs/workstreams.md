# GlazeWM project guide

Use this page to pick up a conversation in Codex or Claude. The topic names match the local
GlazeWM chats. Each chat has its own history. The linked files carry decisions between chats and
between machines that have the same revision.

Start with [project state](../PROJECT_STATE.md) and the [backlog](backlog.md). Pick one topic below.
Check `git status --short --branch` before editing, since several chats can share a working directory.

## Launcher development

Use this for everyday behavior, actions, workspace shortcuts and Present mode.
Start with [result actions](launcher.md#result-actions) or the [workspace manager](launcher.md#workspace-manager).
For example, [WorkspacePicker.cs](../launcher/WorkspacePicker.cs) handles destination choices.
Keep plain Enter predictable. Opening in a free workspace is an explicit choice via Ctrl+K or `@free`.
If the action works but people miss it, continue in [Feature discovery and UX](#feature-discovery-and-ux).

## Search intelligence and learning

Start with the [learning audit](audits/launcher-learning.md) and [result order backlog](backlog.md#result-order).
[Search.cs](../launcher/Search.cs) ranks candidates. [RankingSession.cs](../launcher/RankingSession.cs)
tracks the displayed leader and the comparison order. [RankingStatisticsTests.cs](../launcher.Tests/RankingStatisticsTests.cs)
exercises the measurements.

For the office Copilot case, try `co`, `cop` and `copilot` with both the tab and app open.
Check whether the tab remains in the top three, drops lower, falls below the cutoff or leaves
the candidates. Compare the tab-only scope (`^`) if it disappears. Record positions and conditions
only. The aggregate report cannot identify an individual search.

## Feature discovery and UX

Start with the [discovery audit](audits/launcher-discovery.md) and
[navigation backlog](backlog.md#navigation-scopes-and-settings). Check ordinary search, F1,
Ctrl+K and visible hints. Try an incomplete phrase such as `turn off` as well as the exact feature name.
Trace a missing setting through [SettingsIndex.cs](../launcher/SettingsIndex.cs) and
[SettingLinks.cs](../launcher/SettingLinks.cs). Help uses [FeatureCatalog.cs](../launcher/FeatureCatalog.cs).

## Zebar widgets

Use the [widget guide](zebar.md) for layout, input and rendering. Use the
[collector guide](zebar-collector.md#sampling) for sampling and shared state.
Check which side owns the problem before editing. For example, a graph that clips a valid value
belongs in the widget. A missing sample across screens belongs in the collector.

## Browser integration

Start with the [browser relay](plugins.md#browser-extension-relay) and
[browser installation guide](../installer/README.md#browser-extension-edge-and-chrome).
Trace missing tabs from the extension and [native host](../browser-host/) through
[BrowserTabSearchProvider.cs](../launcher/BrowserTabSearchProvider.cs).
The extension lives in the [plugins repository](https://github.com/mihaelfi/glazelauncher-plugins).
Check browser, profile and extension connection before changing ranking.

## Audits and future ideas

Check [existing audits](audits/) and [manual checks](backlog.md#check-by-hand) first.
For a new finding, capture the user goal, a reproducible example, expected behavior and a way to
verify the fix. Put the status in the backlog. Link longer evidence or designs from there.
Distinguish a proposal from a decision the user has already made.

## Deployment and releases

Use the matching instructions for [launcher](launcher.md#build-and-deploy),
[widgets](zebar.md#build-and-deploy), [collector](zebar-collector.md#deploying-a-new-exe)
or [release bundles](../installer/README.md#build-a-release). Before restarting the launcher,
check clipboard retention and the backup procedure. Record which machine received the build,
what was verified and where to roll back. A local deployment and a Git push are separate actions.

## Handing off work

Add a short note to the relevant area log or backlog item when another chat will continue the work.
Link the existing note in the next conversation. For example,

> **Search intelligence and learning** — The home launcher has paired ranking diagnostics.
> The [learning audit](audits/launcher-learning.md) covers synthetic cases. The next check needs
> the office Edge tab and desktop app open together. Leave ranking unchanged until we see where the tab goes.

Include the branch or commit when known and distinguish local edits, pushed code and installed builds.
Keep personal queries, private URLs, database contents and local chat identifiers out of the public repository.

## Known issues and backups

Sidebar organization stays local to the app. Other machines need the relevant repository changes to
see updated guidance. This guide changes no runtime files or live settings and requires no runtime backup.

## Change log

### 2026-12-19
- Added this topic guide and linked it from project state and the backlog. Existing area docs
  remain the source for implementation, verification and deployment history.
