# R2 · Expire stale hits and recover repeated file searches

[Task order](README.md) · Depends on [R1](r1-selection.md) · Area guides [launcher](../launcher.md), [indexer](../indexer.md)

**Reproduce.** The previous query `rep` returned `C:\report\rep.txt`. The interim path filter also accepts `report`, although GlazeIndex requires a name hit. A ready empty reply clears the cache without notifying the view. Retype the same query after going below three characters. Today it can reuse the miss indefinitely.

## Implement

- In `FileSearchProvider.cs` make the request key include text, limit, open generation and the effective scope/filter. Record the latest wanted key even on a cache hit. A query that becomes ineligible invalidates pending delivery. Start a new generation at launcher open before the first search and invalidate on index configuration changes. Avoid a request per render.
- Keep one pump and coalesce intermediate requests. Discard a reply whose generation or request token is stale, including A → B → A. Release the running flag after exceptions. Notify outside the lock whenever a delivered state changes, including ready-empty and failure. Stop displaying interim rows as soon as the answer contradicts them. Skip interim reuse for filter changes or a path-only match that cannot satisfy the name requirement.
- Distinguish ready with zero hits, incomplete (`IndexReply.Ready` false), and unreachable (null). Show available partial hits with an indexing notice. In Files show a short retry/status hint. Avoid placeholder selection in All. Expose the `IndexClient` retry deadline and honor its 15 s backoff. Revalidate on reopen, explicit retry or renewed eligible input after expiry. A single delayed refresh while still open is sufficient. Cancel it on hide/change. No periodic loop.

## Prove it

Use an isolated pipe as in `IndexClientTests.cs`, a fake clock and counted requests. Verify the example sends an empty notification, same-query reopen after deletion, partial → ready, down → retry, exception recovery, rapid backspace, superseded response and All → Files changing 12 to 60 by default. A redraw of the same ready result must cause zero pipe calls. Keep file aliases, exclusions and UI-thread I/O boundaries intact.
