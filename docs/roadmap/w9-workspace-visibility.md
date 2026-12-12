# W9 · Keep the active workspace visible on a narrow bar

[Task order](README.md) · Depends on no other task · Area guides [zebar](../zebar.md)

**Verify first.** On a narrow display fill both workspace and metrics strips. Focus the last workspace from the keyboard, then the first. Repeat at 125% and 150%, with two monitors, icons on and off, and after a display resize. Record the visible strip and focused button bounds. If both visibility and access already work, document the evidence and close the check.

## If the problem reproduces

- Inspect `zebar-cpu/src/bar.tsx`, `bar.css` and `workspace-apps.ts`. Use the existing Solid model. Keep scroll handling local to the workspace strip. Reveal the displayed workspace by the minimum horizontal offset after focus or layout changes. Follow the displayed workspace of that monitor only. Manual scrolling survives unrelated metric updates.
- Use the existing layout lifecycle or a scoped resize observer with cleanup. Add subtle clipped-edge cues. Apply vertical wheel motion horizontally only for overflowing strips with room in that direction. Keep trackpad horizontal scroll, clicks and existing metrics behavior. Avoid smooth-motion queues and feedback loops.
- No changes to the collector, workspace numbering or GlazeWM focus commands.

## Prove it

Test the offset calculation with fractional bounds, zero overflow, a clipped final item and resizes. Repeat the reproduction steps. Check idle CPU and cleanup after reloading widgets. Record screenshots or measurements without private titles.
