# P3 · Teach repeated actions and offer aliases

[Task order](README.md) · Depends on [P2](p2-action-suggestion.md), [D4](d4-coverage.md) · Area guides [launcher](../launcher.md)

**User experience.** After a user repeatedly opens Ctrl+K and clicks Bring to this workspace, surface “Next time · Ctrl+Enter brings it here”. After repeatedly choosing a long target, offer Add alias. Show only the shortcut actually bound on the currently selected result.

## Rules

1. Track invocation origin in P1 for an allowlisted action, including direct chord, menu, mouse and prepared Help route. Count successful, explicit choices only. After three menu choices across two sessions and no recent chord use, show a hint the next time a compatible result is selected. A direct chord or dismissal retires that hint. Never teach elevated or destructive shortcuts.
2. For a stable aliasable app chosen at least four times across two sessions with eight or more typed characters, offer `Add alias…` if it has none. Keep only an eligible app ID and a length bucket. Let the user supply the name through the existing alias input. Preserve collision warnings, provider switches and existing alias scope. No generated aliases on disk without acceptance.
3. Give one spare hint slot to the most useful eligible cue. Priority is confirmation/errors, navigation and existing shortcuts, P2 action cue, then a coaching or D4 discovery hint. At most one proactive coach cue per launcher opening and one per feature per seven days. Dismiss and pause are available without leaving the search. No modal interruptions, reordered rows, repeated announcements or layout jumps.
4. Keep general hints and learned coaching as separate switches. Tie “show again” to that hint's history only. A saved alias remains a user's setting.

## Prove it

Use a fake clock, session IDs and key bindings. Verify changing Ctrl+Enter semantics by result kind, a command with no shortcut, an alias added during the session, attempts ending in cancellation, off/reset behavior and narrow screens. Ensure disabled learning leaves only D4's static guidance.
