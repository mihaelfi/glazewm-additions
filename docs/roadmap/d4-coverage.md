# D4 · Cover every feature and teach it in context

[Task order](README.md) · Depends on [D3](d3-help.md) · Area guides [launcher](../launcher.md)

**Scope.** Complete the catalog audit for current built-ins and help visible at the point of use. [Topic list](topics.md) is a starting inventory. Treat its IDs as the common vocabulary for the S phase.

## Implementation

- Inventory `Scopes.List`, special syntax in `Query.Parse` and `MainWindow.Search.cs`, command providers, Ctrl+K action families including submenus, `#` variants, shortcuts and Settings pages. Assign every user-facing family to a topic or record a tested reason to omit internal/debug entries. Generate live entries from known scope, plugin and GlazeWM metadata. No second hand-maintained mapping of actual chords. Include connected searches without a prefix, and extensions joined to Tabs. Show only applicable actions.
- Give launcher settings an explicit name. `$` still opens Windows settings. Link launcher setting results using `SettingsIndex` and its existing focus behavior. For Zebar show the actual route through clock → Timer and a popup → gear. Treat those as instructions until a real route exists.
- Replace the combined tip that disappears on either key with independent per-feature hints. For upgraded installs respect `home.keysTip=false`. No replay of dismissed onboarding. Offer at most one static example in spare space, e.g. empty Files → “Try *.zip”, folder → “→ Browse inside”, remote window → “Ctrl+Enter Bring here”. Do not displace confirmation, error or Enter text. After use or dismissal retire that hint, preserve Help. Use only a small set of seen IDs and a reset in Settings. P3 handles behavior-based coaching.
- Extend the data-driven coverage tests. Distinguish GlazeWM bindings that run on Enter in Keys from preparation-only Help. Help announcing a shortcut must agree with its current action and config.

## Prove it

Run the tests with all providers on, off individually and a plugin reconnect with a new prefix. Check that a disabled `#` is explained and literal # search survives. A first-run user who used only Ctrl+K can still find Help. Verify narrow screen, reduced motion and screen reader behavior. Update the older backlog first-run checks to match shipped navigation.
