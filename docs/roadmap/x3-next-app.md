# X3 · Test a single next-app suggestion

[Task order](README.md) · Depends on [P5](p5-ranking-trial.md) · Area guides [launcher](../launcher.md)

**Question.** Do repeated transitions between ordinary applications save steps beyond existing Recent and workspace ranking? Only test after P5 has a usable baseline. Provide separate opt-in and use the P1 privacy controls.

## Trial

Count pairs of confirmed launcher selections of eligible app IDs within a short in-memory session. Start with a two-minute window, at most 100 pairs and 30-day expiry. Exclude browsers with unknown privacy, documents, websites, shell actions and sensitive categories. No system-wide focus tracking. Reset, pause and session lock break the sequence.

Compare against the best existing Recent guess invisibly. Require a consistent lead over at least 50 eligible transitions, across multiple sessions, before a visible trial. As an initial rule require five matching observations and 80% conditional frequency. Show a single labeled suggestion with a reason and dismissal. Keep first selection, empty Enter and explicit query ranking unchanged.

## Exit

Test repeated loops, a new app, excluded events, session boundaries, disabled learning and stale app IDs. Keep only if a visible trial reduces steps without increasing quick corrections or latency beyond P5 limits. Otherwise remove the suggestion and purge experiment counters. Never start an application speculatively.
