# GlazeLauncher and Zebar implementation plan

**Start with [R1](r1-selection.md).** Fix what Enter does before adding suggestions. The first visible discovery milestone is [D2](d2-discovery-controls.md), where `# This window` stays visible beside the scopes. [D3](d3-help.md) lets people search by task. Everything here is proposed work. The [audit](../launcher-audit-2026-12-12.md) is optional background.

## Give Claude one task

> Implement R1 only. Read AGENTS.md and PROJECT_STATE.md first. Follow docs/roadmap/README.md, the R1 brief, its area guide and matching backlog entry. Reproduce the problem, add a failing regression test, implement the fix and run the relevant checks. Update the docs and report evidence, outstanding checks and the next task. Stop after R1.

Replace R1 with the selected ID on subsequent runs. Each brief links the relevant area guides. Read their current sections and use search for details. No need to load sibling briefs, the full audit or the fixture. Launcher source paths start in `launcher/` unless otherwise marked.

## How to pick the next task

- Work top to bottom, one task per session. The IDs after ← are prerequisites. Missing external dependencies or human checks can wait while independent work continues. D5 is a human trial. W9 can run independently. W3–W8 include optional integration work in the separate [plugin repo](https://github.com/mihaelfi/glazelauncher-plugins).
- The [backlog](../backlog.md#launcher) tracks bugs, ideas and pending checks. A brief is a design proposal. Follow the requested scope and keep experiments disabled. X tasks each need a separate decision after the earlier evidence is available.
- Preserve explicit syntax, existing shortcuts, deliberate selection and confirmations. Never execute a guess. Keep the search path local and fast. Learning is optional and erasable. All thresholds are starting values to test.

## 1 · Make results and Enter reliable

- [ ] [R1 · Give real results priority over an automatic hint](r1-selection.md)
- [ ] [R2 · Expire stale hits and recover repeated file searches](r2-file-cache.md) ← R1
- [ ] [R3 · Honor file sort modes through the launcher](r3-file-order.md) ← R2
- [ ] [R4 · Cycle through every window of an app](r4-window-cycle.md)
- [ ] [R5 · Resolve page aliases across browser providers](r5-page-alias.md)
- [ ] [R6 · Record useful actions only after the outcome](r6-action-outcome.md)
- [ ] [R7 · Keep the other strong match in reach as you type](r7-result-continuity.md) ← R1

## 2 · Make existing features visible

- [ ] [D1 · Define the feature catalog and safe destinations](d1-catalog.md) ← R6
- [ ] [D2 · Expose This window, Actions and Help](d2-discovery-controls.md) ← D1, R1
- [ ] [D3 · Make Help searchable and reversible](d3-help.md) ← D2
- [ ] [D4 · Cover every feature and teach it in context](d4-coverage.md) ← D3
- [ ] [D5 · Check discoverability with real tasks](d5-discovery-trial.md) ← D4

## 3 · Understand everyday questions locally

- [ ] [S1 · Build the offline feature-search benchmark](s1-evaluation.md) ← D4
- [ ] [S2 · Match everyday language to catalog topics](s2-intent.md) ← S1
- [ ] [S3 · Offer help in All without hijacking searches](s3-offers.md) ← S2, R1, R2
- [ ] [S4 · Check the whole search journey before learning](s4-quality.md) ← S3

## 4 · Learn from deliberate choices

- [ ] [P1 · Add opt-in local learning and user controls](p1-local-learning.md) ← R6, D1, S4
- [ ] [P2 · Suggest the usual action without moving Enter](p2-action-suggestion.md) ← P1
- [ ] [P3 · Teach repeated actions and offer aliases](p3-coach.md) ← P2, D4
- [ ] [P4 · Learn from corrections and personal vocabulary](p4-corrections.md) ← P1, S3
- [ ] [P5 · Measure contextual ranking before enabling it](p5-ranking-trial.md) ← P2, P4

## 5 · Connect windows, projects and the bar

- [ ] [W1 · Search inside the Explorer folder from #](w1-folder-search.md) ← D3, R2, R3
- [ ] [W2 · Return to a recent window after an interruption](w2-return-list.md) ← D3, R4
- [ ] [W3 · Negotiate exact tab and document identity](w3-plugin-context.md) ← R5, R6, D1
- [ ] [W4 · Return to the exact tab or editor document](w4-exact-return.md) ← W2, W3
- [ ] [W5 · Combine duplicate destinations in All](w5-destinations.md) ← W3, R1
- [ ] [W6 · Link a browser review to its local checkout](w6-review-bridge.md) ← W3, D3
- [ ] [W7 · Preview and resume a saved project](w7-resume.md) ← W5, D3
- [ ] [W8 · Prove additional IDE and terminal integrations](w8-adapters.md) ← W3
- [ ] [W9 · Keep the active workspace visible on a narrow bar](w9-workspace-visibility.md)
- [ ] [W10 · Open a workspace’s windows from Zebar](w10-workspace-picker.md) ← W9, D3
- [ ] [W11 · Find windows from a busy process row](w11-process-picker.md) ← W10

## 6 · Optional experiments only

- [ ] [X1 · Evaluate optional local semantic matching](x1-semantic-search.md) ← S4
- [ ] [X2 · Try push-to-talk as an input method](x2-voice.md) ← S4
- [ ] [X3 · Test a single next-app suggestion](x3-next-app.md) ← P5
- [ ] [X4 · Offer an editable workflow after repeated choices](x4-workflow-drafts.md) ← W7, X3

## Finish a task

1. Run the brief's checks. For launcher changes run `dotnet test launcher.Tests -c Release` from the root. For widgets run `npm test` and `npm run build` in `zebar-cpu/`. For Rust changes run `cargo test --offline` in the affected crate. Follow area-specific checks. Use synthetic data and leave live deployment to a separate request.
2. Update the area guide and [backlog](../backlog.md) per [AGENTS.md](../../AGENTS.md). Tick the task when its deliverable and automated checks pass. Put outstanding live checks under `verify`. Keep a human trial or integration task open until its own required evidence exists.
3. Report changed files, test results, unresolved risks and next eligible ID. A failed experiment with a documented decision to stop is a valid outcome. Never treat an unchecked result as a pass.
