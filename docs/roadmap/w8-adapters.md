# W8 · Prove additional IDE and terminal integrations

[Task order](README.md) · Depends on [W3](w3-plugin-context.md) · Area guides [launcher](../launcher.md), [plugins](../plugins.md)

**Scope.** One feasibility decision per application. First validate the W3 reference adapter against VS Code. Then investigate Visual Studio, Rider and Windows Terminal independently. Put application-specific code in the [plugins repository](https://github.com/mihaelfi/glazelauncher-plugins) under a separately scoped task. The host should work with each adapter absent.

## Decision record

For each app, record tested version, supported event sources, stable window/item IDs, focus acknowledgement, privacy restrictions, startup overhead and behavior when disconnected. Prefer documented host APIs. Prototype with a disposable workspace and explicit opt-in. Start read-only. Never collect buffer contents, terminal commands, scrollback or environment values.

- IDE milestone one lists open documents with project labels. Milestone two focuses one verified document across two windows. Add review links only with an explicit mapping and verified project identity.
- Terminal milestone one determines whether tabs can be identified when inactive or renamed. Use a bounded on-demand accessibility probe only if necessary. Do not infer shell, project or directory from titles. Offer window-only focus if exact activation cannot be verified.

## Exit

Demonstrate two same-name documents or tabs, close/reopen, restart, no project and restricted access. Fail closed to ordinary window rows for ambiguous targets. Record unsupported capabilities and stop there. No background scraping, UI polling or auto-install.
