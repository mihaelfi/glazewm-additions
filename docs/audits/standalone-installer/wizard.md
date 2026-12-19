# Visual installer design and qualification

[Audit and order](README.md) · [Findings](findings.md) · [Release checks](release.md)

**Implemented for testing on 2026-12-19.** [Setup.cmd](../../../installer/Setup.cmd) runs the
[WPF layout](../../../installer/Wizard.xaml) and [wizard](../../../installer/Wizard.ps1) using
Windows PowerShell 5.1. The six pages include examples, bulk choices, review and separate permissions.
The extracted directory is the current distribution. Keyboard profiles are deferred to the next
release. Retry currently rechecks the PC. Per-component resume, alternate layouts and the remaining
[release tests](release.md) are open.

The following describes the target design. Keep the [existing installer](../../../installer/Install.ps1) as the starting
point for one setup engine. Implement each change once for the command line and wizard.

## What a new user sees

1. **Welcome.** Show the desktop in one local illustration. Explain what the launcher, window
   manager and optional bar do. Identify a new installation, an existing managed install, or
   an unmanaged profile. Offer update, change options, repair or remove where applicable.
2. **Check this PC.** Show Windows compatibility, disk space, which prerequisites are already
   present, approvals needed, conflicting profiles, browsers and editor found, policy restrictions
   and whether a restart might be required. Show how to resolve a block.
3. **Choose features.** Provide **Recommended**, **Yes to all**, **No to all** and **Undo**.
   These affect only available optional features. Keep mandatory components visible in a separate
   section. Show unavailable items disabled with a reason. Allow individual changes afterwards.
4. **Review.** Summarize what will be added, changed, removed or left alone. Include sign-in behavior,
   current vs proposed shortcuts, data storage, disk usage, admin prompts and manual follow-up.
   On updates start from effective settings and show the differences. Nothing applies until confirmation.
5. **Install.** Show the active operation, elapsed time, whether Windows is waiting for approval
   and what can still be cancelled. Preserve answers for resume. Offer a readable details log.
6. **Finish.** List results and outstanding steps. Offer a diagnostics run, buttons for settings and
   help, and one short exercise using Alt+Space, an app search and Ctrl+number. Explain how to undo
   the install. If anything failed, offer retry for that part.

## Show the effect of each choice

Use synthetic examples, a small static preview for each state and optional short local animation.
Update the preview when the choice changes. Always provide a text equivalent, keyboard navigation,
visible focus, reduced motion and a layout usable on the lab's 1024×768 screen.

| Choice | On preview | Off preview or alternative |
|---|---|---|
| Zebar | A bar with workspace icons, a right-click window picker and a CPU graph. Preview graph/compact and height. | More usable desktop height. Hide dependent bar options. |
| File indexing | Type part of a filename and find it on the system drive. Explain background indexing and adding drives. | Launcher still finds apps and windows. The index executable may be present but inactive. |
| Clipboard history | Retrieve a previous sample copy. Explain retention, size and how to clear it. | No new history. If existing data could be erased, explain that separately. |
| Browser tabs | Show an app, a window and a browser tab for the same sample query. | Show the app and window. Explain the extension separately from local tab discovery. |
| Browser integration | Show exact tab switching and the step needed in each available browser. | Local search remains subject to the separate tab preference. Never claim a blocked extension is installed. |
| VS Code integration | Jump to an editor tab or recent folder. | Launch VS Code normally if installed. Show why the option is unavailable otherwise. |
| Keyboard layout | Demonstrate the current focus shortcuts. | Windows-friendly layout preserves common browser and Explorer shortcuts. Show actual replacements once agreed. |
| Start at sign-in | Show the desktop ready after sign-in. | Explain how to start GlazeWM manually. |

Bulk choices never accept license or trust changes, elevation, custom-config replacement, clipboard
loss, removal of user data, vendor removal or forced restart. A layout choice has no yes/no meaning.
Keep it separate. Make the privacy consequences of enabling clipboard and indexing visible on Review.

## Engineering sequence

1. Split detection, effective settings, intent, validation, execution and result reporting.
   Define a versioned plan with per-feature availability, current and proposed values, explicit
   edits, actions, dependencies, blockers, required consent, backups and retry information.
   Recheck changing state under a shared operation lock before execution.
2. Make the CLI consume the same plan. Machine-readable results distinguish verified media,
   blocked installation, cancelled, reboot needed, restored, partial and complete. Keep a human
   summary and the current command names. Do not parse English console text to drive the wizard.
3. Prototype a native WPF front end with its own offline runtime. Test starting it on the oldest
   target *before* any prerequisite is installed. Avoid depending on WebView2 for the first screen.
   Use a single local setup entry point and retain the folder layout until extraction, cleanup
   and resume have been tested. Keep setup in the interactive user's session and request elevation
   only for machine operations.
4. Test the same option combinations through CLI and GUI. Compare resolved plans and on-disk results.
   Include keyboard-only use, back/forward, custom adjustments after bulk selection, consent refusal,
   changing available software, cancellation, long paths and non-English usernames.

The distribution choice between an extracted folder with a graphical entry point and a single
self-extracting EXE remains open. The offline payload and setup engine should work for both.
