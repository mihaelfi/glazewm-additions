# D2 · Expose This window, Actions and Help

[Task order](README.md) · Depends on [D1](d1-catalog.md), [R1](r1-selection.md) · Area guides [launcher](../launcher.md)

**Goal.** A returning user can reach both action lists with a mouse and still use the same keyboard shortcuts. Modify `MainWindow.xaml`, `MainWindow.Scopes.cs`, `MainWindow.Search.cs`, `MainWindow.Actions.cs` and the accessibility partial. Reuse the cut corners, focus rings, typography and brushes already shipped.

```text
[ Search apps, windows, files…                           ws 11 ]
[ This window # ]  |  All   Apps .   Windows <   Tabs ^    ›
RECENT
  Visual Studio Code                 2 windows      ↵ Focus
  Project files                      Folder
[ Actions Ctrl+K ]       Ctrl+Enter Open new      [ Help F1 ]
```

## Behavior

- Put This window in a fixed column **outside** `ScopeScroller`. Keep it out of Ctrl+Tab and prefix registration. In search views it opens the originally captured front window via `OpenActionsFor`. Preserve the real preceding query, scope, scroll offset and selection on Back. Typed `#` in All keeps its current semantics. The optional home row remains opt-in. Never recapture the launcher itself. With no usable window show the existing explanation. Hide the control if disabled.
- Use real accessible WPF buttons for Actions and Help. Keep ordinary row click equal to Enter. Actions opens the selected result’s existing Ctrl+K menu. Disable it if no usable menu exists. In nested views replace redundant Actions with Back. Help initially invokes Keys when available, with the fallback instructions from D1 when Keys is off. D3 replaces that temporary route.
- Keep search typing active after clicks. Preserve Tab navigation through results, F1, arrows, Esc, Ctrl+K and Ctrl+digits. Report the target app and shortcut to accessibility clients. Reserve width for controls first. Drop secondary footer hints before truncating labels. Keep the selected row's Enter hint. Never move the initial selection to a discovery control.

## Prove it

Test real WPF layout at 560/640/720 DIP and 100/125/150% with overflowing plugin chips, long titles and both directions of scrolling. Check bounding rectangles, pointer hit testing, UI Automation names and keyboard-only operation, including no window, offline GlazeWM and action confirmations. The first recent still runs on empty Enter. Check that pressing Actions on a file never opens it. Use the existing snapshot method for live checks.
