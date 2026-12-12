# P5 · Measure contextual ranking before enabling it

[Task order](README.md) · Depends on [P2](p2-action-suggestion.md), [P4](p4-corrections.md) · Area guides [launcher](../launcher.md)

**Decision.** Can a workspace/app preference improve the chosen result's position without destabilizing search? Start with a disabled experiment. Keep completed R fixes, exact aliases and accepted mappings in both arms.

## Implementation

- Freeze the candidate list at deliberate selection. Replay both rankers on the same in-memory data. Separate candidate omission from bad ranking. If the missing target was explicitly chosen from a broader scope, count a miss separately. Never claim a reranker fixed an item it never saw.
- Preserve pinned rows, alias/exact matches, quality tier, title versus subtitle, typed prefix, file sorts, and existing `OpenWindowsFirst` preference. Within a tied group start with at most 12 extra points for a confirmed repeated choice of an eligible stable app in this context. Use P1 bounds and decay. Do not boost an entire browser or process to guess one specific tab. No predictions for unverified targets.
- Under opt-in collect bounded totals by family only. Compare top-one rate, candidate coverage, estimated arrows, time-to-success buckets, reopening to choose a different result within five seconds, p95 and idle cost. Treat quick returns as a noisy signal. Delete on reset. Show “insufficient data” below 50 eligible choices per family.
- First run invisibly. A proposed gate for an opt-in visible trial is at least five percentage points gain in first-choice share for a family, no increase in missing candidates and no sustained p95 regression over 10%. Test one family at a time. A visible trial must measure actual corrections and steps. Withdraw the boost if either worsens. Off restores baseline immediately.

## Prove it

Include [R7's typing sequences](r7-result-continuity.md). Check the chosen destination's visibility across prefixes as well as the final first-choice rate. A better top-one score can conceal a disappearing alternative.

Build deterministic traces with conflicting workspaces, stale candidates, repeats, explicit aliases, exact and weak matches, and excluded actions. Record baseline versus experiment counts and thresholds in the area log. A negative result is useful. It does not authorize larger boosts, telemetry uploads or default changes.
