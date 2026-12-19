# Office release audit · 8b42967

**First fix what the launcher remembers. Then protect explicit choices.** Both the desktop app and the tab remained within one Down press in the Copilot test. The remaining ranking problems affect which profile gets a pin, what wins after a different query, and whether a date sort means what it says.

The installed launcher reports the same commit as this checkout. This review covers the 2026-12-17 package documented in the [deployment notes](../../launcher.md#change-log). It changes no application behavior. [Evidence and replay](evidence.md) · [Backlog](../../backlog.md#launcher) · [Original plan](https://github.com/mihaelfi/glazewm-additions/blob/7311d4f/docs/roadmap/README.md)

## Follow-up on 2026-12-19

The table below describes the original build. Local source now includes A1–A10. See
[regression tests](../../../launcher.Tests/ReleaseAuditTests.cs) and [deployment checks](../../backlog.md#launcher).
All 1,881 launcher and 46 widget tests passed. The widget production build, Windows PowerShell 5.1 setup tests
and a plan-only run against a new widget bundle also passed. The tests used isolated data. Later on 2026-12-19 the home launcher and widgets were updated. See the [launcher deployment](../../launcher.md#change-log) and [widget deployment](../../zebar.md#change-log).

| Help results | First before → after | Top three before → after |
|---|---:|---:|
| 20 audit questions, now used for development | 12 → 19 | 13 → 20 |
| 36 original held-out paraphrases | 20 → 20 | 25 → 25 |
| 180 original development questions | 180 → 180 | 180 → 180 |

The remaining audit miss in first place was project resume, second behind recent windows.
All 44 ordinary controls received zero automatic offers. Keep offers off by default.
Next, verify cancellation with temporary clipboard entries on a VM, then test two office browser profiles,
project launch latency and the live process picker. The older 1.0.5 bundle is missing the browser host.
Use a fresh complete bundle for the release rehearsal.

## Local desktop check

On 2026-12-19 an isolated WPF host loaded the published x64 launcher DLL with the home search options,
a fresh ranking database, the GlazeWM snapshot, the installed app catalog and the built-in Chrome tab reader.
The resident launcher stayed on 8b42967. The test did not execute a search result or change real preferences.

1. With Windows Terminal running and a temporary background Chrome tab titled **Terminal**, the tab ranked first
   and the app second from `te` through `terminal`. Down selected the app and a refresh preserved that selection.
2. Four simulated app picks for `ter` in the test database made the app first at `ter`. The tab led at `te` and
   `term` through `terminal`. Repeated at 25 ms and 160 ms per step including backspacing and a jump to the full
   query. The lead changed eight times. Across 22 steps both choices stayed in the first two and the highlight
   matched the leader. `^terminal` returned the tab first.
3. The temporary browser profile was unidentified, so the tab could be selected but could not learn a preference.
   In an identified Chrome profile a separate test pin promoted a second matching tab to first. The office
   extension, identical URLs in different profiles and the specific Edge/Copilot case still need testing.
4. F1 → “stop remembering what I type” requested `LearnFromPicks`. At first that left the history buttons below
   the viewport. After grouping them and adjusting scrolling, the switch had focus and all four controls fit
   at 940×660 and 680×420. A direct jump to Erase focused its button without invoking it. Diagnostics were off
   and the test log contained zero picks. The temporary profiles and test databases were removed.

## Work queue

The order below is my recommendation. Take one row at a time. Each link goes to the failure, code and conditions for closing it. A1–A3 belong before any expansion of personalization. A4 is a release safeguard. A8 and A9 can proceed independently.

| Order | User impact | Evidence |
|---|---|---|
| [A1](fixes.md#a1-private-results) | A private tab can leave a readable URL in local ranking data | Reproduced with built-in and plugin rows |
| [A2](fixes.md#a2-durable-changes) | A reset can appear to work, then a forgotten pin returns after restart | Reproduced with a failed database write |
| [A3](fixes.md#a3-learning-controls) | Turning learning off and resetting still leaves a search prefix in the pick log | Reproduced, consistent with internal docs, unclear in Settings |
| [A4](fixes.md#a4-clipboard-retention) | An update can discard clipboard history without a timely warning | Documented deployment incident, retention now on here |
| [A5](fixes.md#a5-query-identity) | Picks for one long query can override an exact answer for another | Reproduced |
| [A6](fixes.md#a6-file-sort) | Repeated choices can override an explicit date sort | Reproduced with ordered provider rows |
| [A7](fixes.md#a7-tab-identity) | A query pin can apply to the wrong browser profile | Reproduced with built-in Edge rows |
| [A8](fixes.md#a8-project-resume) | Resume can open more than confirmed or open the same target twice | Two reproductions, projects off here |
| [A9](fixes.md#a9-process-picker) | If verification fails at Enter, Zebar can still focus a window | Source review, needs a fault-injection test |
| [A10](fixes.md#a10-discovery) | Help struggles with new wording and some important settings | Measured on shipped and fresh questions |

## What to keep

- **Copilot continuity.** With a synthetic Edge extension, the tab won for `co`, GitHub Copilot won for `cop`, then the tab won through `copilot`. Each time the other choice was second. Preserve this behavior even if the top choice changes. Test the real office extension with two profiles and the actual page title.
- **Discovery.** Keep the visible This window, Actions and Help controls. F1 gives people a place to ask questions. Keep automatic offers in All off by default while vocabulary coverage is limited. The matcher was fast in the release benchmark. The next improvement is relevance.
- **Workflows.** The release includes Explorer-scoped search, recent windows, review links, saved projects, and workspace and process pickers. Zebar uses its own picker. The IDE adapter decision record and proposed extra integrations are distinct from working adapters. Verify the real browser and editor versions before judging a missing integration.

## What comes after the fixes

1. **Make failures explainable.** Extend Ctrl+K › Ranking with the winning reason, including a pin, learned first choice, explicit sort or held selection. For a result visible under `^` but absent in All, show whether the section was disabled, capped or filtered. Keep diagnostics local and omit personal text.
2. **Measure cost to the user.** On synthetic typing sequences, count top-three losses while a target still matches, first-screen presence, arrows to the selected result and mismatches between highlight and Enter. Record missing candidates separately. The current [report](../../../launcher/RankingReport.cs) sees completed picks. It cannot measure abandoned searches or distinguish an intentional second choice from a correction. For human trials use aggregate counts with consent.
3. **Try one optional Ctrl+K suggestion.** Existing learning predicts the item. The [action proposal](https://github.com/mihaelfi/glazewm-additions/blob/7311d4f/docs/roadmap/p2-action-suggestion.md) asks what to do with it. Start with folders and one reversible action, such as Open shell here from an editor. Keep Enter and numbered actions stable. Require repeated success across sessions, an explanation, dismissal and a working reset. Compare actual steps saved against increased corrections.
4. **Delay larger prediction experiments.** Reconsider sequence, time of day, embeddings or voice once the measurements show a specific problem they can solve. Check first-open latency after a cold start across monitors separately from matcher time. The deployment note's single 282 ms observation is a reason to measure, not a performance baseline.

## First handoff

> Start with A1 in docs/audits/8b42967/fixes.md. Read AGENTS.md, PROJECT_STATE.md and the matching launcher and backlog sections. Reproduce PrivateTab and JoinedEdge using the evidence page. Add permanent regression tests for the desired behavior, keep both Copilot choices reachable and preserve ordinary non-private results. Run the affected tests and the Release suite. Update the docs. Stop before changing live data, deploying or starting A2.
