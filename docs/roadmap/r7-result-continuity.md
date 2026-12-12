# R7 · Keep the other strong match in reach as you type

[Task order](README.md) · Depends on [R1](r1-selection.md) · Area guide [launcher](../launcher.md)

**Goal.** In All, someone types `co` → `cop` → `copilot` with an Edge tab and the desktop app open. Either may win. Keep the other strong choice one Down away. No prefix, learning, new setting or change to the winner required.

~~~text
Top matches
  Copilot                Desktop window · ws 12     ↵ Focus
  Copilot - chat         Edge tab · ws 12           ↵ Switch
~~~

## Reproduce and distinguish the causes

The report includes a loss as early as `cop`. The following temporary Release tests on commit `2ddd017` reproduced a loss **at the full word**. The earlier transition and the work PC's provider state remain unverified.

Use `RankingTests`, an empty usage store, default settings, workspace 11 focused and the real `BrowserTabSearchProvider` with synthetic tab `Copilot - chat` on 12. Use a fake window provider at priority 24 with an open `Copilot` on 12. Use `context.Match` for all titles. Run every prefix from `co` onward. The tab won through `copilo` in all three cases. The desktop window won at `copilot`.

| Additional candidates | Tab position in All at full word | Windows | Tabs |
|---|---|---|---|
| None | 2 | 2 | 1 |
| Five windows named `Notes - Copilot N` on 11 and four apps named `Tools for Copilot N` | 11 | 2 | 1 |
| Three other tabs titled exactly `Copilot` on 11 | Absent | 5 | 4 |

Positions omit headers. In [Search.cs](../../launcher/Search.cs) one winner precedes capped sections. Earlier sections can bury a strong result. The fourth tab can miss the three-row cut entirely. A missing provider item needs a different fix.

For each prefix compare source snapshot, matching and suppression, uncapped kind rank, emitted position, viewport and selected ID. Test the joined extension via `PluginScopeMember` as well as the built-in reader. Cover refresh and supersession between keystrokes. If a still-open tab vanishes before ranking, isolate the provider failure separately. Never reinsert a stale row. Use synthetic IDs in tests, no personal traces.

## One alternative in All

1. Leave `Ranked.Compare`, top hit, Enter and ordinary section order unchanged. For plain text of at least two characters with a strong title winner, consider one different destination family. Start with browser tab versus running desktop window or app. Treat an app and its running window as one family for this choice. Exclude the tab's own host window as a duplicate. Never combine on title alone.
2. Before `KeepBest` discards candidates, use the current `keyed` list. Require a current, enabled, actionable title match of Strong or Exact with the same leading name as the winner. Compare whole leading tokens case-insensitively, so `Copilot` and `Copilot - chat` qualify and `Copy` does not. Allow a known vendor label only with verified app metadata. No fuzzy, subtitle-only or history-based promotion.
3. Prefer the last displaced winner among those qualifying alternatives. Keep one stable identity in the open search view across strict end-appends, including intermediate refreshes. Resolve it anew each time. Clear on mismatch, removal, source change, replacement, Backspace, scope switch or close. A query typed in one go or pasted still gets the best qualifying counterpart by the normal comparator. Never retain executable rows, give score bonuses or write preference data.
4. Show both under **Top matches** once each. Remove the promoted row from its section and count it toward that section's existing allowance. Keep original totals and Show all links for remaining hidden items. Skip promotion if the pair already appears first and second. Preserve zero-sized sections, aliases, pins, explicit scopes, structured queries and R1 selection behavior. No new sorting pass, provider calls or I/O.

## Prove it

- Convert the three cases above to regression tests. Assert the exact prior tab ID in the first two selectable rows throughout typing, including the cap case. Check the reverse winner, two profiles, a closed tab, an unrelated prefix extension, a replaced query and direct full-word input. No stale activation or second copy.
- Force the winner to change at `cop` using a late window or tab refresh. Verify both directions with deliberate selection and Enter. Check actual visibility in a narrow launcher. Run the existing ranking and performance suites.
- For [P5](p5-ranking-trial.md), measure how often a still-eligible winner falls outside the first three after another character. Count source loss, section truncation and genuine loss of match separately. Alternating between two valid destinations alone is no evidence of a permanent preference.
