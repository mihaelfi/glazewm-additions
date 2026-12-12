# X1 · Evaluate optional local semantic matching

[Task order](README.md) · Depends on [S4](s4-quality.md) · Area guides [launcher](../launcher.md)

**Start only if** S4 records recurring vocabulary misses after ordinary synonyms and typo handling. A small prototype must beat S2 on unseen questions to justify a model dependency. Keep this out of the installer and shipping search path during evaluation.

## Experiment

Use the S1 fixture plus fresh paraphrases collected independently of tuning. Compare lexical search, a local semantic index of public catalog descriptions, and a hybrid that only reranks low-confidence Help matches. Freeze the model version, redistribution terms, size, hardware and dataset. No input to hosted services. Keep personal item labels, history, plugin payloads and paths out of the index. Preserve exact shortcuts and explicit scopes. Only propose D1 topics.

Measure top-three change, new misses, negative intrusions, cold start, peak memory and warm p95. Report absolute counts. Proposed gate is at least five percentage points of improvement on fresh examples with no lost exact queries or new negative intrusions. Leave automatic offers off. If there are too few examples for a meaningful comparison, report inconclusive.

## Exit

Verify no-model, damaged-model, offline and cancel paths use the deterministic matcher immediately. Keep an opt-out that unloads the model. Record a separate packaging decision before integrating anything.
