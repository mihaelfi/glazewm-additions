# R4 · Cycle through every window of an app

[Task order](README.md) · Depends on no other task · Area guides [launcher](../launcher.md)

**Reproduce.** Construct windows A, B and C of the same app on workspaces 11, 12 and 13. Update both the focused workspace and window after every call to `Actions.NextAppWindow`. The current sort puts the active workspace first on every press and yields A → B → A forever.

## Implement

- Keep `NextAppWindow` deterministic and free of side effects. With no focused member prefer a local window first. Once a member has focus, step to its successor in a stable ring. Use numeric workspace order then stable GlazeWM window ID, with a deterministic fallback for nonnumeric names or missing IDs. Do not sort by focus or incoming enumeration order. Wrap at the end.
- Derive the ring only from the running members supplied by `AppSearchProvider` in `SearchProviders.cs`. Keep existing tray-only, packaged app, minimized restore and Terminal matching behavior. Use the same candidate in `ActionKits.App`, `FocusOrCycle` and `PreviewTargets.ForApp`. Preserve Bring here's explicit remote preference and make that target clear in its label.
- If a window disappears between preview and Enter, validate ID and handle against the live snapshot. Refresh or report unavailable instead of focusing another app. Explicit window and tab result actions keep their own targets.

## Prove it

Add tests next to `WindowPreviewTests`. Test 0 via the app provider, 1, 2 and 3+ windows, two on one workspace, focus outside the app, an initially remote choice, shuffled snapshots, close/open during cycle, an unmapped workspace and monitor removal. With stable membership each ID must occur once per pass. Repeated previews must never advance a cycle. Live check three disposable windows on different workspaces.
