# Present mode replay cases

[Audit and fix order](present-mode.md) · 2026-12-19 · [4f742cf](https://github.com/mihaelfi/glazewm-additions/tree/4f742cf)

The review used the published x64 launcher DLL in an isolated WPF host. No live input hooks were enabled. The host read the local GlazeWM binding catalog for aggregate counts. All examples with names, commands and paths used synthetic data. The existing tests passed, including cases that explicitly expect the workspace interpretation of Ctrl+3 in a generic launcher context.

```powershell
dotnet test launcher.Tests -c Release --no-restore --filter "FullyQualifiedName~PresentModeTests|FullyQualifiedName~LauncherKeysTests|FullyQualifiedName~SettingLinkTests|FullyQualifiedName~ProviderTests.Present"
```

132 passed. This includes related tests outside Present mode. The following probes were additional observations, outside that count.

## Keyboard replay

Build a `PresentCatalog` with an empty external binding list, `KeyCatalog.LauncherKeys(new LauncherSettings())` and `PresentCatalog.WindowsShortcuts`. Use `PresentState(null, true, true, true)`. Match chords using `PresentKeys.Parse`, then compare with the UI paths in [LauncherKeys](../../launcher/LauncherKeys.cs), [Input](../../launcher/MainWindow.Input.cs), [Help](../../launcher/MainWindow.Help.cs) and [Actions](../../launcher/MainWindow.Actions.cs). The matcher receives one launcher-open flag for all those screens.

| Gesture and context | Observed matcher output | Acceptance criterion |
|---|---|---|
| Esc in ordinary search or Help | Save project checklist instructions, also Enter and Ctrl+Enter, tagged for a launch outcome | Close or go back in the actual view. No launch outcome. |
| Ctrl+3 or Ctrl+0 in Ctrl+K | Send to workspace 3 or 0 | Identify action row 3 or 10. Keep workspace behavior when that action is actually chosen outside the list. |
| Ctrl+Shift+3 inside actions | No line. The handler returns RunRow. | Show the action's Shift variant when available. |
| Ctrl+C with preview selection | Copy the result's path, address or value | Say “Copy selection”. Never show the selection. |
| Space on an image with empty query | No line. The handler returns ViewImage. | Show “View image” only when that action fires. |
| Ctrl+Enter on a checklist | Generic second action description | Show “Save checked items”. |
| Ctrl+S or Ctrl+F in a normal search | Folder sort or widen search even outside a folder | Use the actual handler. Omit a command the launcher ignored. |
| Ctrl+K and right arrow | Ctrl+K lists right arrow as another key, right arrow alone is suppressed | Distinguish browsing, opening actions and moving the caret. |
| F1, Ctrl+U with default navigation, Ctrl+, | Help, move selection up, launcher settings | Preserve these. Also verify Ctrl+U with navigation disabled. |
| Type `#` or select an F1 setting with Enter | No printable-key caption for `#`. Enter has a generic run caption. | Announce the opened feature or destination from the UI event. |

Grouping the launcher's parsed bindings by chord yielded 17 shared chords with different titles. These were Enter, Ctrl+Enter, Esc, Ctrl+C, Ctrl+0 through Ctrl+9, right arrow, left arrow and Backspace. This is a collision count, not 17 proven user-facing failures. Separately, the local GlazeWM catalog contained 37 entries with 50 combinations, all parseable.

## Discovery

The command column checks the built-in command provider with Present mode on. The F1 column uses the first displayed Help row with the built-in catalog and all features available. Apps, files and connected plugins were excluded. A dash means no direct result from that provider.

| Query | Command provider | First F1 destination | Desired behavior |
|---|---|---|---|
| `present`, `presenting`, `presentation`, `show keys`, `screencast` | Present toggle | Present switch | Keep |
| `show keystrokes` | Present toggle | Result actions | Present switch |
| `show keys on screen` | — | Keyboard shortcuts | Present switch |
| `stop presenting` | — | Always on top | Explicit off command and Present switch in F1 |
| `hide keys` | — | Remove from Recent | Explicit off command and Present switch in F1 |
| `turn off presenting` | — | Present switch | Also offer explicit off in Commands |
| `presentation settings` | — | General launcher settings | Present page |
| `configure present mode` | Present switch | Present switch | Keep |
| `show mouse clicks`, `highlight clicks` | — | Present switch | Click ripple switch |
| `click ripple` | Click ripple switch | Click ripple switch | Keep |
| `bigger keys` | — | Consistent shortcuts | Present size |
| `choose presentation screen` | — | Open with | Present display |
| `pause presentation` | — | Present switch | Explain the current behavior until Pause exists |

## Privacy and lifecycle checks

- **Caption.** Create a GlazeWM entry using `KeyCatalog.Describe(["shell-exec demo.exe C:\\Demo\\Client\\plan.txt --meeting=sample"])` and match the assigned chord. The resulting title contains the path and meeting argument. Test the title separately from the optional outcome.
- **Project.** Pass a synthetic result with `UsageKey = ProjectService.KeyPrefix + "example"` and `Title = "Project: Demo client"` to `PresentMode.SafeName`. It returns the full title. This checks the formatter. Timing of a live Enter was not measured.
- **Repeat.** Push a hit, set its outcome to a synthetic workspace, and push the same hit again after 200 ms. The line retains the previous outcome at ×2. The [controller](../../launcher/PresentMode.cs#L257) skips a new expectation when that field is populated.
- **Display limit.** Use `LineQueue(4)` and a real `PresentOverlay` with motion disabled. Add four distinct hits. Simulate the relevant steps of a settings change with unchanged layout by calling `Configure` and clearing just the queue. Repeat twice without an idle fade. Queue counts were 4, 4, 4. Canvas child counts were 4, 8, 12. Extra cards may be clipped. This measured retained UI objects, not 12 simultaneously readable lines.
- **Not exercised.** Physical keyboard and mouse hooks, refusal by Windows, actual presentation software, switching live monitors and plugin acknowledgements. Claims about those paths in the audit are code review findings or proposed checks.

## Implementation checks

2026-12-19 · The tables above describe the pre-change build. The revised Release launcher passed 1,967
tests, the widget pack passed 46 and the collector passed 57. Repeatable commands from the repository root
with dependencies restored are below.

```powershell
dotnet test launcher.Tests -c Release --no-restore
Push-Location zebar-cpu
npm test
npm run build
cargo test --offline
cargo clippy --all-targets --offline
cargo build --release --offline
Pop-Location
```

A separate local WPF host used synthetic input and temporary preferences. Preview started no hooks.
A simulated keyboard refusal at startup and on reinstall left the mode off. Ctrl+K, Esc, F1, ignored
editing keys, click teaching, Ctrl+Shift+2, stale replies, the window signal, Pause, Resume, Replay,
Stop, both presets and private command lookup passed. After 12 hits interleaved with unrelated saves,
the queue and visible canvas both contained four cards. A nonexistent fixed display paused input.
The host did not exercise physical hotplug, an actual plugin, the live widget process or a screen share.

For the remaining checks use [the verification list](../backlog.md). A modifier plus a drag is still
only a click ring. There is no verified gesture event from GlazeWM to label it.
