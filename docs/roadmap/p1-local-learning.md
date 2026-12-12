# P1 · Add opt-in local learning and user controls

[Task order](README.md) · Depends on [R6](r6-action-outcome.md), [D1](d1-catalog.md), [S4](s4-quality.md) · Area guides [launcher](../launcher.md)

**Boundary.** Keep today's `usage.json` frecency compatible. Add a separate preference store for new features. Default off until the user chooses “Learn from my choices”. No legacy import, network, raw event log, background tracking or implicit consent from existing frecency. This task ships controls and a tested data path, with no visible ranking changes.

## Contract

- Capture only an in-memory invocation token, selected action ID, eligible result family, sanitized extension bucket, coarse foreground app ID, source workspace, session marker, outcome and time bucket. Collect inside the launcher. Use a whitelist of normal families and stable app/action IDs. Skip private/unknown browser contexts, clipboard and its previews, environment, web search, paths as strings, titles, URLs, raw plugin IDs, secrets, elevation, destructive, paste, send, power and confirmation actions. Avoid collecting query text. No data when paused.
- On R6 completion, count each successful eligible choice once. Keep item frecency separate. An explicitly allowed Copy path action may contribute its action ID only even when `NoUsage` skips item credit. Preserve plugin opt-outs. Rejections, cancellations and unconfirmed dispatches do not teach. Use a single writer, immutable read snapshots, atomic delayed save and no per-key disk I/O.
- Under the launcher data directory store `preferences.json` with integer schema version, rows keyed by context tuple, last five eligible action IDs with coarse session tags, bounded counters, last-used day and dismissal flags. Limit to 500 contexts, expire inactive ones after 90 days, evict oldest first. Drop corrupt rows. Leave unreadable or future versions untouched, disable writes and show a recovery message.
- In launcher Settings add a searchable Personalization page. Show status, learned rules and reasons, pause/resume, forget one and reset all learned preferences. Reset clears pending memory and scheduled writes. User-saved aliases, accepted vocabulary mappings and Open with rules have separate explicit removal and survive a learning reset. Explain this distinction and the separate existing Recent behavior.

## Prove it

Test clean install, upgrade, previous settings, corrupt and future files, interrupted writes, bounds, expiration, concurrent callbacks, pause during an action, reset before deferred save and restart. Scan temporary preferences and logs for unique synthetic secret markers. Update settings search tests and any smoke page counts. No new idle timer when disabled.
