# R6 · Record useful actions only after the outcome

[Task order](README.md) · Depends on no other task · Area guides [launcher](../launcher.md)

**Reproduce.** Run an ordinary Open action that throws IOException. Both global and workspace usage gain a point. `RunWaiting` records after the initial reply, even when the later focus operation fails.

## Implement

- Introduce one completion path spanning `MainWindow.Actions.cs` (Execute, ExecuteWaiting), `Actions.cs` (Run, RunWaiting), and `ResultActions.cs`. Capture source workspace, target override, original item ID and invocation ID before hiding. Keep existing UI transitions, shortcut precedence, confirmation and plugin error presentation. Keep `ResultRun` for Present mode separate from completion.
- Outcomes are `Succeeded`, `Dispatched` (Windows accepted an ordinary shell request), `Cancelled`, `Failed`, and `Unknown`. Propagate known false/declined outcomes instead of silently treating a completed Task as success. Adapt legacy delegates incrementally. Never infer success from a swallowed failure. An acknowledged shell dispatch can count for ordinary existing item usage. Only confirmed success can teach new preferences. Cancelled, failed, unknown, empty usage keys and `NoUsage` never increment item scores.
- Await required `Then` work before reporting success. A dismissed wait, stale open generation or failed follow-up must not teach the wrong result. Commit at most once for each invocation on the UI thread. Preserve target-workspace credit and the explicit pre-exit flush in `WindowsActionSearchProvider`. Skip learning session-ending commands. Do not block the UI on a slow app or UAC.
- Add stable action IDs for the affected paths. Log outcome, provider and safe ID. Remove raw paths, favorite URLs, plugin item IDs and dynamic action titles from these execution logs, including failure paths. Preserve existing user-visible error detail locally.

## Prove it

Fake session, shell and plugin tests cover success, throw, false, declined elevation, accepted dispatch, timeout, second Enter, keep-open, reply then failed focus, stale reply, invocation repeated and each usage flag. Assert exact deltas on both scopes, no sensitive markers in logs, unchanged `usage.json` compatibility and a flush before simulated shutdown. Never invoke a real power action.
