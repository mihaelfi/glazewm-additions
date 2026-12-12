# W3 · Negotiate exact tab and document identity

[Task order](README.md) · Depends on [R5](r5-page-alias.md), [R6](r6-action-outcome.md), [D1](d1-catalog.md) · Area guides [launcher](../launcher.md), [plugins](../plugins.md)

**Deliverable.** A backward-compatible, opt-in host contract and fake provider fixtures in this repo. Design the wire examples in `docs/plugins.md` first. A separate [plugins repository](https://github.com/mihaelfi/glazelauncher-plugins) owns the real browser and editor adapters. Track their versions and validation separately. Do not claim a working integration from host tests.

## Contract

- Inspect `PluginProtocol.cs`, `PluginHost.cs` and `PluginConnection.cs`. Negotiate optional versioned capabilities for exact identity, active-item changes, project context and focus acknowledgement independently. Older peers omit them and retain existing behavior. Unknown versions or unsupported fields fall back per capability.
- Example normalized activation at the host boundary
```json
{"version":1,"instance":"i1","sequence":42,"item":"t7","window":"w2","profile":"p1","private":false,"cause":"user"}
```
  Bind IDs to the authenticated or established connection and current snapshot. Verify the window association. Ignore stale sequence numbers, unknown items, invalid types, overlong values and ambiguous associations. A disconnect invalidates every token. Accept focus requests only for a currently published target. Acknowledge by request ID with focused, closed, refused or unknown outcome.
- Request optional identity details only for an enabled consumer. Use typed local path, exact HTTP(S) URL plus profile, or paired project key. Keep transient, omit private and unknown privacy data. No text from pages, document contents, shell commands, credentials or logging of payloads. A provider cannot dictate a launch or a local project binding.

## Prove it

Test old/old, old/new, new/old and new/new fixtures, activation before snapshot, ID reuse across profiles, malformed payloads, private items, late acknowledgements and reconnect storms. Record which capabilities are independently usable.
