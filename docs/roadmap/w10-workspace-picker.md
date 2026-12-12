# W10 · Open a workspace’s windows from Zebar

[Task order](README.md) · Depends on [W9](w9-workspace-visibility.md), [D3](d3-help.md) · Area guides [launcher](../launcher.md), [zebar](../zebar.md)

**Goal.** Left-click remains workspace focus. Add a labeled secondary interaction to show that workspace’s windows, with an accessible keyboard equivalent. Keep existing context-menu actions. Show a small count for repeated app icons with a full count in the accessible label.

## Build host first

1. In `App.xaml.cs` and the existing single-instance command handling, add a show-only Windows filter such as `--windows-on 12`. Accept exactly one valid workspace ID from a live snapshot. Handle cold start and an already visible launcher. Keep this separate from `@12`, which specifies a destination. Never move or activate a window on receipt.
2. Show **Windows on 12 ×**. Allow text narrowing inside it, clear to all Windows and use ordinary Back. Revalidate membership on Enter. Handle an empty workspace, offline GlazeWM, a workspace disappearing mid-list and transient startup with an explanation. Register with Help.
3. Use existing GlazeWM updates in `workspace-apps.ts` and `bar.tsx`. Reuse the supported Zebar launch path with a fixed executable and validated numeric argument. No shell interpolation or new polling. Disable the integration with a clear setup hint when unsupported. Ensure the older launcher cannot accidentally toggle via an unknown argument.

## Prove it

Test repeated and hidden windows, overflow after badges, malformed requests, already-open launcher, two monitors, workspace moves and mixed-version installs. Verify one secondary click opens the list without also focusing the workspace. Run both suites.
