# S3 · Offer help in All without hijacking searches

[Task order](README.md) · Depends on [S2](s2-intent.md), [R1](r1-selection.md), [R2](r2-file-cache.md) · Area guides [launcher](../launcher.md)

**Behavior.** Keep D3 explicit entry words. A question or strong task phrase with no good ordinary answer may show a single **How to…** link below ordinary results. Enter on that link opens the exact Help topic and prepares nothing else. No automatic action. Keep the typed text intact for Back.

## Routing

- Dedicated Help uses the complete S2 matcher. In All, exclude empty input, single ordinary words, known scopes, explicit aliases, calculator or web queries, typed/quoted paths, file filters, workspace targets, private contexts, clipboard, URLs and plugin prefixes. Treat explicit help queries locally. Never forward text entered inside Help to plugins. Ordinary All search continues under its existing provider rules.
- Try approximate spelling only when exact tokens are weak. Allow one insertion/deletion/substitution or adjacent swap for words of at least five letters against the small catalog vocabulary. No approximate shortcut, number, negation, path or app-name inference. Discount fuzzy-only score. Bound expansions and cache results by catalog generation.
- Start with two independent task signals, score ≥60 and margin ≥15 over the runner-up. Suppress on contradiction, negation, a strong ordinary match or an unambiguous alias. Recheck after late arrivals. Never insert above a concrete result, steal selection, or turn no-match Enter into execution. If only the hint is visible, Enter may open Help. R1's automatic-hint policy applies. Prefer the more relevant of loose search and Help, never both.
- Keep the offer controlled by `search.featureSuggestions` with a Settings description. Default off until the S1 gates pass. Disabling restores D3 behavior without removing Help. No network or model.

## Prove it

Add controls for common app names, paths, smart punctuation, disabled providers, exact aliases and late plugin/file arrivals, plus misspellings like “transfre this window”. Verify a plain search for chrome, a document titled Move Window and typed `??` continue to win. Record the full S1 results and whether the offer can ship enabled.
