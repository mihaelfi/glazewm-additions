# S1 · Build the offline feature-search benchmark

[Task order](README.md) · Depends on [D4](d4-coverage.md) · Area guides [launcher](../launcher.md)

Use [queries.tsv](queries.tsv) as a labeled test fixture in `launcher.Tests`. It is synthetic and independent of personal history. Keep it out of the application and release bundle. Include it as a linked test input or embedded test resource. [Topics](topics.md) fixes the ID vocabulary.

## Runner

- Parse the UTF-8 TSV literally, including the single quote-mark query. Fail on duplicate normalized questions, wrong column count, missing topic or split. The `dev` split is for iteration. Keep the `holdout` paraphrase per topic out of rules, examples and tuning. Record its first score before tuning and freeze the set. These are authored examples, not independent user validation.
- Use a deterministic fixture with a managed front window, another monitor, compatible result and enabled built-ins. Test ranking in dedicated Help independently of whether a given action can run. Score the `all-negative` inputs in All with realistic ordinary provider fixtures. Their expected outcome is no *automatic help offer*. Explicit web, calculator, alias and prefix handling remain authoritative.
- Report correct-first, correct-in-first-three and missing ID counts per split, with worst confusions. Compare D4 word search against S2 and S3 on the identical snapshot. Measure warmed median and p95 for matching alone and the existing `SearchPerfTests` with Help integration on and off. Include plugin churn and a large synthetic catalog.

## Acceptance

The baseline can be poor and must be recorded honestly. Proposed release targets for S3 are ≥90% top-three on holdout (at least 33/36), zero negative intrusions and zero unrequested actions. Keep ordinary All median below the existing 5 ms target on comparable hardware and flag sustained p95 regressions over 10% on three paired runs. If the baseline itself misses a target, report paired results. Keep automatic offers disabled if quality gates fail. Never block the dedicated Help entry on the experiment.

Check in a small result table with build, fixture version, sample counts and elapsed units. No real search text. Changes to labels require an explicit reason and rerunning both baselines.
