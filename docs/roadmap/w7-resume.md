# W7 · Preview and resume a saved project

[Task order](README.md) · Depends on [W5](w5-destinations.md), [D3](d3-help.md) · Area guides [launcher](../launcher.md), [plugins](../plugins.md)

**Goal.** Save an explicitly named group of destinations. Show a dry run before changing the desktop. Do not learn projects from history. Use a new versioned user-managed local file separate from P1.

## Interaction

- **Save project** opens a checklist. Start empty. Allow a selected local folder, an editor workspace and individually chosen ordinary HTTP(S) pages with a named browser profile. Show exactly what will be stored. Reject private or ambiguous sources, credentials, token-bearing links, executable arguments and missing profile bindings. Never persist the whole session.
- **Resume** classifies each member as Open, Missing, Ambiguous, Unavailable or Unknown using W5 identity checks. Highlight conflicts. Unknown is common when a provider is offline. Exclude it from automatic opening. Allow individual focus, edit, rename and delete.
- **Open missing** previews the chosen missing members. Recheck before each invocation, track in-flight requests and refresh after completion. Use standard typed actions. Cancel stops remaining work. Surface per-member failures and retry only selected failures. No closing or minimizing unrelated windows. A workspace move needs its own explicit reviewed list of affected windows. Exclude shared windows unless clearly selected.

## Prove it

Run twice immediately, then after acknowledgements. The second run opens zero duplicates. Test a mixed success, two matching windows, missing plugin, file moved, profile deleted, corrupt store and cancel mid-run. Removing the group leaves the underlying files, pages and applications alone.
