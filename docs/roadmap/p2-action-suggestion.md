# P2 · Suggest the usual action without moving Enter

[Task order](README.md) · Depends on [P1](p1-local-learning.md) · Area guides [launcher](../launcher.md)

**Example.** A folder selected from an editor suggests Open shell here. From a browser the same result can suggest Copy path. This is an alternate action. Enter on the result retains the existing default.

## Selection policy

- Start with built-in folder and file actions. Use stable IDs, e.g. `folder.shell`, `path.copy`, `path.reveal`. Track eligible ordinary defaults such as Open in the denominator. Use only confirmed outcomes from P1. Never infer from dwell, previews, opening Ctrl+K, hover or a failed attempt.
- First consider result family + extension bucket + foreground application + source workspace. Then drop workspace, then application, then extension. Consult broader buckets only if a narrower one lacks five observations. Do not override a split local history with a global favorite. Require at least four of the last five choices across at least two launcher sessions. These are starting values, covered by tests.
- Intersect the winner with available, safe actions for this exact row when it becomes selected. Reject inactive, confirmation, elevated, removed or already-default actions. Recheck before execution. Do not build expensive children to test whether a suggestion exists. Use existing shortcut metadata or an explicit submenu route.
- Show a single low-priority “Often used here” cue with its existing chord. In Ctrl+K let the user invoke the suggested alternate from a separate labeled control. Preserve row indices, Ctrl+digits, arrow order and filter results. Provide Why, Forget and Hide. “Always use” may navigate to an existing supported Open with rule editor, with explicit save. No implicit default change.

## Prove it

Test 3/5, 4/5, one session, conflicting workspaces, incompatible foreground, broad fallback, unavailable winner, stale context and reset. Verify a suggestion cannot displace a confirmation or update while navigating the menu. Paused/off hides predictions. Test with menu open and keyboard plus mouse. Compare with S4 for typing and first-selection latency.
