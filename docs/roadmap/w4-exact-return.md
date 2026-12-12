# W4 · Return to the exact tab or editor document

[Task order](README.md) · Depends on [W2](w2-return-list.md), [W3](w3-plugin-context.md) · Area guides [launcher](../launcher.md), [plugins](../plugins.md)

**Goal.** Return to a document even if the containing window never changed. Extend the same W2 list. Start with one enabled adapter, then validate the other independently in the [plugins repository](https://github.com/mihaelfi/glazelauncher-plugins). Require W3 events and verified focus support per source.

## Build

- Join a deliberate active-item event to the matching foreground window. Allow a short bounded reorder buffer for focus arriving just after the event. Ignore background tab updates, enumeration order, previews, programmatic activation without a deliberate user choice, private or unclassified sources and stale connection epochs.
- Replace the fallback window entry for that visit with its exact item. Keep multiple distinct documents in a single window. Deduplicate on connection, profile and stable item identity. Derive descriptions at render time. Show profile and workspace when needed. Retain W2 limits, wipe behavior and memory-only policy.
- Recheck before activation. Wait for the matching acknowledgement. On closure or refusal, report it and offer the containing window only if still verified. Never reopen a URL, infer from a title or learn from a failed focus.

## Prove it

Use fixtures for two profiles on the same URL, two editors with the same basename, reordered events, a closed tab, a detached tab, a disconnected adapter and an old plugin. Live check browser → editor → call → same document, including a same-window tab switch. Keep integration pending until the corresponding external adapter passes.
