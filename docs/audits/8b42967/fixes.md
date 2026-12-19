# Fixes and acceptance checks

[Work queue](README.md) · [Evidence and replay](evidence.md). All changes below are proposals. Names in backticks such as `PrivateTab` identify methods in the [synthetic probes](ReleaseAuditProbe.cs.txt).

## A1 Private results

**Observed.** `PrivateTab` used a built-in tab with `IsPrivate=true`. `JoinedEdge` used a negotiated identity-capable plugin that explicitly marked its tab private. Each test simulated committing a successful switch. Both left the synthetic page address in a readable score key. The built-in case also wrote a pick. These tests establish a local persistence path. They say nothing about what the user's real data contains.

**Cause.** [Built-in rows](../../../launcher/BrowserTabSearchProvider.cs#L159) and [plugin rows](../../../launcher/PluginSearchProvider.cs#L310) build [page or title keys](../../../launcher/RankingMath.cs#L119) regardless of private state. [UsageStore](../../../launcher/UsageStore.cs#L208) updates scores even before checking eligibility for query logging. Destination pairing already considers privacy. The ranking path needs its own enforcement. [Execution logs](../../../launcher/Actions.cs#L73) also interpolate action titles and usage keys for ordinary actions.

**Fix and prove.** Carry explicit eligibility with the result through all actions, including combined rows. Deny persistence for private items. When browser privacy is unknown, withhold page-specific history. Cover browser window titles, per-site and workspace scores, pins, cached aliases, log messages and pending writes. A private choice must not change weights or the previous-pick chain. Keep switching available. Use safe action IDs in diagnostics. Test with unique markers in URLs, titles and errors, including restart. Provide a user-controlled cleanup path for prior data. Never assume historical keys reveal which were private.

## A2 Durable changes

**Observed.** `ResetWriteFailure` saves a pin, forces the next deletion to fail in a temporary SQLite database, removes the failure and saves again. In memory the pin was gone. After reopening it was back.

**Cause.** [Flush](../../../launcher/UsageStore.cs#L716) clears pending changes before [the transaction](../../../launcher/RankingDb.cs#L229) succeeds. A failed write logs the error but drops that batch.

**Fix and prove.** Serialize flushes, retain uncommitted changes for bounded retry and let newer mutations win. Distinguish a failed commit from a maintenance failure after commit. Surface unsaved state in Settings. Test reset followed by pin, pin followed by forget, repeated failure, shutdown, retry, and no duplicated log events. A successful retry followed by restart must preserve the final state.

## A3 Learning controls

**Observed.** `OffAndReset` turned learning off, picked an ordinary result and reset learned ordering. The learned pair count was zero. The readable typed prefix remained in the pick log. The behavior is documented in [the settings guide](../../launcher.md#settings-file), but the [Settings copy](../../../launcher/SettingsWindow.xaml#L488) describes only usage frequency and recency when off. Reset also removes manual ranking pins. The log is pruned to 90 days or 50,000 rows at maintenance time.

**Fix and prove.** Separate ordinary Recent, learning and optional diagnostics. Stop collecting typed content when learning is off. Prefer counts without literal queries for optional measurement. Explain what reset preserves, offer a separate history erase control and preserve explicit pins unless included by choice. Check pending saves, reset during an action and next startup. No surprise import from the older file. Verify the off state on an upgrade and a fresh install.

## A4 Clipboard retention

**Observed incident.** The [deployment record](../../launcher.md#change-log) reports lost clipboard history when the launcher restarted with retention off. Retention is now on here. The [settings label](../../../launcher/SettingsWindow.xaml#L733) warns what the toggle does, but a later update can trigger deletion outside Settings. [Configure](../../../launcher/ClipboardHistory.cs#L179) also wipes history at startup in this mode.

**Fix and prove.** Make the existing deployment checklist machine-checkable. Before a planned restart, show whether history will be discarded, allow postponement and preserve the user's retention choice. Warn before directly turning history off and show a session-only cue in Clipboard. Avoid silent backups of intentionally ephemeral content. Test with disposable data across restart, cancellation and both retention states. Follow the installer checks in AGENTS.md for any installer change.

## A5 Query identity

**Observed.** `LongQuery` picked a longer result three times for `release plan alpha`. For `release plan beta` it then beat an exact title match. A pin for the first query was also reported as pinned for the second. Both queries share `release plan`. [QueryKey](../../../launcher/RankingMath.cs#L61) truncates before [pin and latch lookup](../../../launcher/UsageStore.cs#L423).

**Fix and prove.** Separate exact identity from partial credit. Use the short prefix only for bounded ranking hints. Require an unambiguous full-query match for automatic first place and exact pins. Minimize stored text. Treat old truncated keys as ambiguous and give users a way to review old pins. Test shared prefixes, a query exactly 12 characters long, punctuation, mixed scripts, backspacing and reload. Explicit aliases and exact targets should retain precedence over inferred choices.

## A6 File sort

**Observed.** `ExplicitSort` supplied a newest-first pair with the index provider's ordering metadata for `*.zip sort:modified`. After three picks of the older file it appeared first. [KeepSourceOrder](../../../launcher/Search.cs#L590) deliberately excludes pins and learned first choices. This is a product conflict with the sort label. The probe isolates the launcher after retrieval.

**Fix and prove.** Respect explicit sort order through selection and display. A preference can be shown as a badge. Decide how to present explicit pins separately from the sorted list. Test date, size, ties, late replies, aliases, pins and identical prefixes such as `sort:modified` and `sort:size`. Preserve use-based order for relevance searches.

## A7 Tab identity

**Observed.** `CopilotProfileIdentity` created two Edge profiles with different tabs at one URL. Pinning the second for `cop` also marked the first pinned and left the first on top. [TabKeys](../../../launcher/RankingMath.cs#L119) uses the browser and page without the fragment. The built-in provider omits profile identity from that key.

**Fix and prove.** Use verified browser and profile identity for page-specific credit and pins. Distinguish page preferences from transient tab IDs. For ambiguous or identical copies, retain the explicit choice of live tab for the current session and explain any page-wide pin. Avoid inferring identity from titles. Test two profiles, two tabs in one profile, fragment-routed pages, changed tab IDs, old keys and disconnected providers. Preserve the two-choice behavior in `JoinedEdge`.

## A8 Project resume

**Observed.** In `ProjectPreviewChanges`, one of two folders was already open. The [preview](../../../launcher/ProjectService.cs#L227) offered to open one. Closing the other before invoking the prepared action caused both to be dispatched. `ProjectRepeat` dispatched the same folder twice when the desktop snapshot had not yet changed. [OpenMissing](../../../launcher/ProjectService.cs#L308) considers the whole project again, checks before its pause and has no pending-target guard. Projects were off on this PC.

**Fix and prove.** Freeze the previewed target set. Refresh after any delay and only shrink the confirmed set. Ask again to expand it. Deduplicate pending opens until confirmed or timed out, then show explicit retry. Test changed membership, delayed launch, cancellation, two invocations, failure and unknown provider state. An unchanged second invocation must dispatch zero duplicates.

## A9 Process picker

**Source finding.** [The collector client](../../../zebar-cpu/src/collector.ts#L34) can return `unavailable`. On a second check of a previously exact PID match, [choose](../../../zebar-cpu/src/windows-panel.tsx#L124) rejects `gone` and a verified handle mismatch. An unavailable reply falls through to focus. A stale focus was not observed live.

**Fix and prove.** Keep the picker open with Retry or a labeled app-wide list. Require a fresh positive match for an exact-process choice. In a mocked test start with a valid PID and start time, then simulate timeout, 404, ended process, reused handle and a valid reply. Assert zero focus calls until verification succeeds or the user explicitly chooses a broader list. Do not add polling.

## A10 Discovery

**Measured.** See [the evaluation](evidence.md#help-quality). The first result on a new question can sound plausible and still lead to the wrong destination. `only search the folder I have open` led to file location. `how can I make the search box wider` led to app search.

**Fix and prove.** Start with the verbs and objects in the seven misses, including direction, active folder, launcher size, copied text and restoring a group. Add a direct route to learning and history controls. Extend [catalog coverage](../../../launcher/FeatureCatalog.cs) and test [the displayed Help rows](../../../launcher/HelpSearch.cs) with enabled, missing and disabled contexts. Include examples that distinguish home pins, ranking pins and always-on-top. Keep a fresh set separate for final evaluation. Preserve zero automatic suggestions on ordinary searches. Hold the [original target](https://github.com/mihaelfi/glazewm-additions/blob/7311d4f/docs/roadmap/s1-evaluation.md) of 33/36 in the first three before reconsidering default offers.
