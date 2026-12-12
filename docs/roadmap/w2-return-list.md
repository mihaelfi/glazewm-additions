# W2 · Return to a recent window after an interruption

[Task order](README.md) · Depends on [D3](d3-help.md), [R4](r4-window-cycle.md) · Area guides [launcher](../launcher.md)

**Walkthrough.** Switch editor → browser → call. From the call, find **Return to recent windows** through Help or Commands. The browser and editor are first, even if both share a workspace. Choose one to focus exactly that live window. Leave Alt+D, existing Recent and empty Enter alone.

## Build

- Provide a separately switchable session history, initially off. Use the existing `GlazeClient.FocusChanged` subscription path in `App.Composition.cs`. Keep at most ten distinct managed window identities in memory, with the current window suppressed in the displayed list. Resolve display names from the live snapshot. Do not persist titles, handles or movement history.
- Record settled external focus, ignoring repeats, overlays, launcher UI, previews, restore transitions and intermediate launcher-driven focus hops. On a confirmed deliberate focus count only the final destination. Correlate against GlazeWM ID and process lifetime. Drop closed or reused handles, purge on disconnect, session lock, disable or Clear. Exclude private and unknown browser contexts if privacy cannot be determined.
- Render via existing window rows with a workspace label. Revalidate on Enter. A missing window removes the row and explains why. No reopening, moving, shell launch or guessed replacement.

## Prove it

Replay deterministic focus events with a fake clock. Include two same-title editors, a call on another monitor, a focus bounce, an external user switch during a delayed launch, overlay preview, disconnect, handle reuse and restart. Exercise an eligible browser and a browser without privacy metadata. Verify no polling and no new disk history.
