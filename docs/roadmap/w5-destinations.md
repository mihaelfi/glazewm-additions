# W5 · Combine duplicate destinations in All

[Task order](README.md) · Depends on [W3](w3-plugin-context.md), [R1](r1-selection.md) · Area guides [launcher](../launcher.md), [plugins](../plugins.md)

**Walkthrough.** A file already open in the editor can show a single row with **Focus editor**, **Open another way** and **Show in Explorer**. An open tab can carry a favorite badge. Limit grouping to All. Leave explicit scopes and aliases intact.

## Build

1. After providers produce candidates, before visible caps, construct a transient map of exact verified keys. Browser match requires a unique open tab and favorite with the same browser/profile and URL. Keep fragments, query order, port and path semantics. Exclude inferred history matches. Files require a unique verified local absolute path and compatible filesystem comparison. Skip remote editors, unsaved files, ambiguous links, aliases and approximate title matches.
2. Group one pair only. Carry both original IDs into the composite so selection survives a late match. Preserve the winning score, explicit intent, current open-first preference and any held Enter action. Display which action Enter will perform. Offer other operations via Ctrl+K with their source, availability, confirmations and enabled state.
3. Revalidate on invocation. If focus failed, let the user choose an alternate action. Credit only the source that actually succeeded. Never persist a new merged history key.

## Prove it

Test both arrival orders, late arrivals while navigating, duplicate checkouts, URL anchors, two profiles, two open tabs, missing favorites, private mode, disabled sources, closed items and scoped queries. Measure added work with large candidate sets. No filesystem probes or plugin calls in ranking.
