# R5 · Resolve page aliases across browser providers

[Task order](README.md) · Depends on no other task · Area guides [launcher](../launcher.md), [plugins](../plugins.md)

**Reproduce.** Save `qqzz` → `url:https://example.org/docs`. A built-in active tab titled Docs resolves it. Connect the fake joined browser plugin with the same PID and page. The title still works but the alias disappears. Built-in search skips this PID, the alias fallback sees the page as open, and the plugin uses its item ID.

## Implement

1. Reuse the joined-tab fixtures in `PluginTests.cs`. In `BrowserTabSearchProvider.cs`, `PluginSearchProvider.cs` and `App.Composition.cs` build one query-local map of eligible page candidates. Include active exact URLs and joined browser push items with validated HTTP(S) URL. Match existing saved URL keys alongside plugin aliases. Reuse the launcher’s page normalization for compatibility. Never synthesize a new saved URL from a title or History guess.
2. Prefer a live extension row for the same verified tab, then a built-in exact tab. Preserve native instance ID, preview, profile badge, action and alias identity. Distinct tabs or profiles remain distinct choices. Do not use title alone to collapse rows. Resolve suppression from actual eligible rows, including provider switches, scope, connection and stale window checks. Limit this change to URL alias resolution. Leave normal title search replacement alone.
3. Offer one existing open-page fallback when there is no usable exact tab. A guessed URL can be a labeled alternative but cannot suppress that fallback. Keep private and ordinary sessions separate. Never make a private URL persistent as part of this feature.

## Prove it

Test All and Tabs, active and background, plugin-only, disconnection between render and action, re-enable, no URL, mixed profile coverage under one PID, two profiles on the same page, query/fragment variations and a closed page. Assert exact row IDs, action routing and no duplicate launches with fake invocations. Preserve explicit plugin aliases. If a particular extension lacks an exact URL, retain fallback and document that limitation. No protocol change required.
