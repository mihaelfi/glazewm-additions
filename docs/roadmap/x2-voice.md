# X2 · Try push-to-talk as an input method

[Task order](README.md) · Depends on [S4](s4-quality.md) · Area guides [launcher](../launcher.md)

**Question.** Can someone find a feature hands-free when they do not know its shortcut? Prototype a user-started input control inside Help. Require a conscious opt-in and an available local speech recognizer. No continuous listening, wake word, cloud fallback or new global hotkey.

## Interaction

Press and hold the mic control to show a live recording indicator. Release to stop and place recognized words in the editable Help box. Escape, blur, a short time limit or closing the launcher cancels capture and any pending result. Give an accessible start/stop equivalent. Never send simulated Enter. An ambiguous transcription stays editable. Require normal target choice and all confirmations.

Keep audio and intermediate text transient. No recording files, logs, history or preference updates. When device access is denied or recognition is unavailable, keep the keyboard usable and explain the missing capability.

## Exit

Use synthetic transcripts for deterministic tests and a consenting local speaker for a comparison with typing. Cover accidental release, stale callbacks, language mismatch and interruption. Measure time and unaided success on the same D5 tasks. Require zero unintended actions and a demonstrated benefit for the intended user. Otherwise leave it out. Disabling must release audio resources immediately.
