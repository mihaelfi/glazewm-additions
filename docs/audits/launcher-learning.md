# How well does the launcher learn?

19 December 2026 · Audited [b3b7635](https://github.com/mihaelfi/glazewm-additions/commit/b3b7635) · [Launcher guide](../launcher.md) · [Work queue](../backlog.md#result-order)

**Keep the current defaults until the report can measure alternatives.** A repeated choice can beat a stronger spelling match. When one short query has two legitimate destinations, the same rule can keep choosing yesterday’s favorite. The synthetic runs below reproduce both outcomes. Personal measurements stay outside this repository.

**Follow-up on 19 December.** The home launcher now includes the first two measurement steps below.
Settings › Ranking statistics and `debug:ranking-report` now share an aggregate summary. The findings
below describe the audited commit. New paired measurements require learning and local diagnostics.
The observed pick stays fixed, so the comparison measures position only. Older picks have no paired rank.
The tests are in [RankingStatisticsTests](../../launcher.Tests/RankingStatisticsTests.cs).

An isolated Release host alternated diagnostics off and on for 50 measured searches each after warm-up.
The fake app provider reused a fixed array with a previously selected item. Median time for 100, 1,000
and 5,000 candidates was 0.07, 0.51 and 3.72 ms off, and 0.12, 0.88 and 6.33 ms on in one run.
These timings include in-memory ordering and exclude live provider I/O and rendering.

## 1. A repeatable comparison

[LearningAuditTests](../../launcher.Tests/LearningAuditTests.cs) uses a temporary database, a fixed clock and five synthetic application results. A is a strong title match for `ch`, B is a weaker word-start match, and three weaker matches fill out the list. Every step scores the next choice **before** recording it. The clock advances one minute per pick. Each run starts fresh with no pins. Learning off still includes the legacy item and workspace usage boost.

| Eight intended picks in order | Winners with learning | First with learning | First with legacy |
|---|---|---:|---:|
| AAAAAAAA | AAAAAAAA | 8/8 | 8/8 |
| BBBBBBBB | AAABBBBB | 5/8 | 0/8 |
| AAABBBBB | AAAAAABB | 5/8 | 3/8 |
| BBBAAAAA | AAABBBAA | 2/8 | 5/8 |
| ABABABAB | AAAAAABA | 3/8 | 4/8 |
| BABABABA | AAAAABBB | 3/8 | 4/8 |

All intended choices remained in the top three. Legacy chose A first throughout. These are deliberately constructed stress tests. A personal improvement rate would require observing the same candidate set and the same selected item under both orderings.

**Why the reversal hurts.** In [UsageStore](../../launcher/UsageStore.cs) a lower-ranked pick earns 1.5 credits, first place earns 1.0. After three exact picks with sufficient remaining score, a destination can outrank even a stronger text match. The strongest eligible pair wins. A manual pin wins over that. Three early B selections can keep B first for three consecutive selections of A. With alternating intent, both choices can accumulate enough credit to compete. Globally increasing the weight of previous choices would amplify this problem.

## 2. The Copilot case

[RankingTests](../../launcher.Tests/RankingTests.cs) replays `co → cop → copi → copil → copilo → copilot`. The controlled office case includes the Edge tab, a running GitHub Copilot window, an installed consumer app, other matches and an exact learned preference for the window on `cop`. The tab wins at `co`, the window at `cop`, and both stay in the first two throughout. The shorter `coilot` case also keeps both. Additional fixtures cover crowded sections and competing tabs. [ReleaseAuditTests](../../launcher.Tests/ReleaseAuditTests.cs) checks profile identity.

The protection in [Search](../../launcher/Search.cs) applies to eligible tab/desktop pairs sharing a matched title word. It does not guarantee visibility for two desktop results, a tab that the browser did not supply, or every pair of similarly titled tabs. Verify the real extension in the office with a background tab, an active tab, two profiles, a narrowed window and an alternate query such as `pilot`. Capture only positions and whether the original destination survives.

## 3. Where today's numbers mislead

| Finding | Consequence | Correction |
|---|---|---|
| [TypingTrace](../../launcher/RankingReport.cs) retains a top ID per state. The same `tab → app` change occurs whether the tab ends second or disappears. Same-text provider refreshes can also count as changes. | A change of leader cannot measure the original Copilot failure. | Track the displaced leader’s position at the next prefix and on refresh separately. Distinguish visible, below the list cap and absent from candidates. |
| A provider can place a row before the sorted results. In the controlled fixture the first selectable row was `cmd:direct` and `LastTopId` was `cmd:match`. | A trace can disagree with what Enter would do. This synthetic case establishes a code path, not its frequency. | Keep the ordering algorithm’s previous winner separate from the displayed first selectable row used for measurement. Use the same eligibility rules as result numbering. |
| `TopAt` measures the start of the **final uninterrupted** run in first place. Earlier wins can still give null. | The report’s “never first” label is ambiguous. Text lengths include pasted text. | Label null as “no sustained first recorded”. Report text length after settling only for valid first-place observations. |
| [UsageStore.Record](../../launcher/UsageStore.cs) logs a pick only with learning, diagnostics, eligible context and a recorded action. [PickFor](../../launcher/MainWindow.Search.cs) omits browsing and workspace picker rows. | The on/off lines do not form a current experiment. Abandoned searches are absent. Direct `app @free` and picker launches have different query attribution. | Record coverage separately. Compare the chosen item's positions with both orderings on one candidate set. Separate launch, focus and move when analyzing actions. |
| A stored pick lacks the full candidate set, action, scope and a current query identity. Older diagnostic rows can retain readable queries. | Historical picks cannot reconstruct a counterfactual ranking or reliably show the same repeated query. | Keep raw text out of diagnostics. Offer a separate cleanup for old diagnostic text that preserves scores, pairs and pins. |

## 4. Implementation order

1. **Correct the report.** Add rank 1, 2, 3, 4+ and unknown counts, separate typed and empty queries, and show sample size, time span and coverage. Label leader changes on edits and refreshes separately. Show only aggregate data in a read-only launcher report. Test empty logs, dropped candidates, provider-pinned rows, private scopes, filtered rows and canceled actions.
2. **Measure both orders locally.** When diagnostics are enabled, compare the same successful pick at its observed rank and its rank with the legacy scoring rule. Reuse the same provider output and explicit sort order. Preserve pins and compare each ranking’s own prefix history. Keep transient IDs in memory. Persist only aggregate wins, losses, ties, visibility and timing. Check latency before enabling broader use. This estimates rank differences for observed picks, not what someone would have chosen under a different UI.
3. **Test one change at a time.** Compare an ambiguity-aware promotion rule against current behavior. Test holding off on a forced first place when recent picks are split, while keeping both alternatives visible. Preserve strong repeated preferences, explicit pins and the user's arrow selection. Reject a change if it improves first place by hiding alternatives or losing the stable B case.
4. **Then consider context.** Evaluate sequences only when ordered pairs actually repeat across sessions. Use time and foreground app as optional tie-breakers. Keep ordinary Enter predictable and show a suggested alternate action separately.

## Reproduce the controlled cases

From the repository root, run the following command. The probe prints synthetic IDs and scores only. It needs no installed browser, desktop app or personal ranking data.

```powershell
dotnet test launcher.Tests -c Release --filter "FullyQualifiedName~LearningAuditTests|FullyQualifiedName~Typing_copilot|FullyQualifiedName~Live_case_the_GitHub_Copilot|FullyQualifiedName~CopilotProfileIdentity" --logger "console;verbosity=detailed"
```
