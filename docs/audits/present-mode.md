# Present mode audit

2026-12-19 · [Reviewed build 4f742cf](https://github.com/mihaelfi/glazewm-additions/tree/4f742cf) · [Replay cases](present-mode-replay.md) · [Launcher guide](../launcher.md)

**Implementation update, 2026-12-19.** The findings below describe the earlier build. The
[launcher guide](../launcher.md#using-it) describes the revised controls and privacy boundaries.
[Verification](present-mode-replay.md#implementation-checks) separates the checks that passed in isolation
from the remaining physical tests.

**Start with what reaches the audience.** Make user-provided names and command arguments private by default, make Stop clear the old cards immediately, then have the launcher describe the action it actually accepted. These changes matter more than adding another list of shortcuts.

The current mode already has a useful foundation. It starts off, filters ordinary typing and injected keys, reads GlazeWM bindings, supports a chosen monitor, honors reduced motion, and exposes a tray switch, badge, search command and settings jump. All 50 combinations in the local GlazeWM catalog parsed. The replay found 17 launcher combinations with more than one title. Several are intentionally suppressed or benign. The [examples](present-mode-replay.md) show which ones actually mislead.

## Fix order

### P0 · Keep private details out of the overlay

- [KeyCatalog.DescribeOne](../../launcher/KeyCatalog.cs#L169) includes a shell command's arguments. [PresentCatalog](../../launcher/PresentKeys.cs#L190) copies that description to the card. A synthetic binding displayed a path and meeting argument. This happens even with outcomes off. A card on a shared display can reveal details from a shortcut used elsewhere.
- [SafeName](../../launcher/PresentMode.cs#L124) trusts every `cmd:` and `key:` title. [Saved projects](../../launcher/ProjectService.cs#L420) use `cmd:project:` with a user-supplied name. The formatter accepted a synthetic client name. Opening the project menu alone bypasses execution. Running a member action can pass the owning project's name to the outcome formatter.
- Use a separate, allowlisted caption for each action. Use “Run external command”, “Open project member”, “Switch tab” and “Copy selected text”. Keep names, URLs, clipboard values, typed text, command arguments, paths and arbitrary plugin captions out of the event. Preserve full details in the private Keys view. Check both the card title and outcome with synthetic marker strings.
- [Turning off](../../launcher/PresentMode.cs#L157) appends a notice and leaves previous cards until the 1.2-second timer and fade finish. Immediately clear cards, ripples, pending responses and queued events from the old session. A brief neutral “Off” notice can stand alone. If a shared monitor disconnects, offer a strict option that pauses until the chosen screen returns. A fixed output currently restricts click rings, while recognized keys still come from all screens.

### P1 · Explain the actual action

[PresentCatalog.Add](../../launcher/PresentKeys.cs#L218) gives each chord to its first catalog entry. The [keyboard handler](../../launcher/MainWindow.Input.cs#L49) and [action handler](../../launcher/MainWindow.Actions.cs#L465) have more information. They know about selection, Help, menus, previews and confirmation. Reordering catalog entries just changes which context gets the wrong label.

1. Preserve the global GlazeWM and optional Windows shortcut paths. For launcher keys, emit a small event after the UI resolves the command, with an action ID, trigger, input method, invocation ID and safe status. Include mouse and keyboard invocations. Emit nothing for unhandled editing. Represent prefix actions using the scope or menu entered. Never capture free text to recognize `#`, `^` or `@N`.
2. Describe the chosen action with a short verb phrase. Show “Open actions”, “Run action 3”, “Copy selection”, “View image”, “Save checked items”, “Open preview settings” or “Back to search”. Show alternate keys only for equivalent actions in the current context. Never show Esc and Ctrl+Enter as equivalent to Enter in a checklist.
3. [ResultRun fires](../../launcher/MainWindow.Actions.cs#L331) before a reply or failure. [LauncherRan](../../launcher/PresentMode.cs#L112) ignores its action argument. Separate requested, awaiting confirmation, succeeded and failed states. For a slow plugin, wait for its actual reply using the invocation ID. If success is unknowable, keep the neutral action. Leave the 500 ms snapshot heuristic for external window manager activity.
4. Protect latency. Avoid a second search or any plugin call on the input thread. Coalesce a hook notification and the matching UI action into one line. Test fast Enter followed by Esc, a click followed by Enter, a late plugin reply, a second press to confirm, and repeats with changing outcomes.

### P1 · Help people find it and stop it

Use one set of names for Commands, F1 and Settings. Keep the existing toggle for `present` and `demo`. Add explicit `start presenting`, `stop presenting`, `hide keys` and `show keys on screen`. A stop request while already off must never turn it on. Route click, size and display questions to their own controls. Preserve F1's preparation-only behavior. See the [observed searches](present-mode-replay.md#discovery).

### P1 · Keep the display and state accurate

| Finding | What to change and verify |
|---|---|
| [Apply](../../launcher/PresentMode.cs#L189) clears the queue on every settings change. [Configure](../../launcher/PresentOverlay.cs#L322) clears cards only for layout changes. A four-line replay retained 12 cards after two unrelated changes. | Keep one source of truth for visible cards. Preserve unrelated updates, trim on a line-limit change, recalculate idle time on timing changes, and clear old outcomes when hidden. Verify with hints, pins and the keep-lines option. |
| [Repeated key](../../launcher/PresentMode.cs#L247) increments the count but a line with an outcome skips the next expectation. | Keep ×N, clear the old outcome and track the newest press. In a row of Alt+H presses the last focused application should win. |
| [TurnOn](../../launcher/PresentMode.cs#L134) sets On before input startup. [InputHooks](../../launcher/PresentInput.cs#L179) can report keyboard failure or log a failed mouse hook. Reinstall ignores the result. | Report actual availability to the tray, badge, Settings and F1. Roll back keyboard failure, show partial mouse availability, offer retry, and test failure without installing system hooks. |
| The [display band](../../launcher/PresentOverlay.cs#L334) uses the requested line count and scale without fitting the height. Eight large lines need 784 logical pixels before margins. | Cap lines to the usable work area, prioritize the action over alternate keys, and trim long outcomes. Verify at 150% scaling with the top bar and taskbar visible. |
| [TurnOn](../../launcher/PresentMode.cs#L139) resets the binding mode and starts a background rebuild. | Check turning on inside resize mode, quick on/off/on, a reconnect and a settings edit during rebuild. Publish only the newest catalog. Treat these as timing risks until reproduced. |

## What newer features need

| Since the original overlay | Audience behavior worth adding |
|---|---|
| Help, `#`, scope chips, action lists and Settings links | Show the destination once, including clicks. A demo of `#` should teach viewers how to open it. |
| Consistent shortcuts, Ctrl+U and shared result actions | The key table already brings in Ctrl+U, F1 and the consistent Ctrl+Enter wording. Replace generic text with the actual selected action. |
| Clipboard selection and large image view | Distinguish copying highlighted preview text, copying a result and opening an image. Preserve the ban on showing typed spaces. |
| Recent windows, combined rows, review links, projects and browser profiles | Describe the chosen operation with a generic label such as “Return to last tab” or “Focus local checkout”. A combined row's primary item may differ from the action target. |
| Plugin shortcuts and focus acknowledgements | [Keys](../../launcher/KeySearchProvider.cs#L39) gets plugin declarations. [Present mode](../../launcher/PresentMode.cs#L182) omits them. Use validated action IDs and completion signals. Never copy a plugin's arbitrary display text directly. |
| Zebar workspace clicks, window picker and timer | Consider an opt-in event for confirmed actions such as “Switch workspace” or “Start timer”. Today a click ring alone gives no explanation. Keep it push-based and omit process titles. |

## Additions for the next demo

1. **Pause and clear immediately.** One configurable shortcut, a launcher command and a visible Paused badge. Stop collecting while paused. Resume with an empty history. A separate Clear action keeps the demo running. Avoid assigning a conflicting global key by default.
2. **Preview before sharing.** A Settings button plays synthetic cards on the chosen screen without starting hooks. Show the effective size, placement and line limit. Allow moving the card stack away from subtitles or shared controls. Explain the difference between sharing a screen and sharing a single window.
3. **Teach by clicking.** When someone clicks Actions, Help or This window, show the action and its shortcut. One click on Actions can teach Ctrl+K. For mouse gestures add a modifier and drag indicator only when the gesture is known.
4. **Optional audience-safe launcher view.** During a demo, hide Home recents, clipboard previews, tab thumbnails, file paths and profile labels in the launcher itself. Make this reversible for the session and avoid changing ordinary search history or preferences. The overlay alone cannot protect what the launcher window displays.
5. **Speaker controls.** Offer compact single-card and teaching presets. Allow holding or repeating the last safe card for a question. Keep this in memory and clear it on pause or exit.

## Done when

Run the [replay](present-mode-replay.md), then check physical keys, mouse, AltGr, a real screen share, mixed DPI, unplug/replug, GlazeWM reconnect and a real plugin refusal. Check latency with the overlay off and on. Include one observer unfamiliar with the launcher. Ask them to repeat three actions from the demo without coaching.
