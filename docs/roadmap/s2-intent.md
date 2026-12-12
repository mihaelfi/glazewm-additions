# S2 · Match everyday language to catalog topics

[Task order](README.md) · Depends on [S1](s1-evaluation.md) · Area guides [launcher](../launcher.md)

**Deliverable.** A pure offline `FeatureMatcher` that returns ordered feature IDs, confidence components and matched spans. Inputs are Help text, a D1 snapshot and coarse context flags. The matcher cannot invoke a destination. Begin in dedicated Help.

## First scoring model

1. Preserve the original display string. Match literal shortcuts first, including `#`, `??`, `@3`, `!`, `Ctrl+K` and `*.zip`. Normalize remaining text using Unicode normalization, invariant case, punctuation boundaries and whitespace. Cap at 256 characters and 24 tokens for this path. Retain direction, negation, numerals and relevant symbols.
2. Recognize longer phrases first (“always on top”, “send here”, “open with”, “new window”). Classify verb, object, direction and qualifier. Map send/transfer/relocate → move, application/program → app. Treat desktop as a workspace only with contextual evidence. Monitor and workspace are distinct. Downweight question filler. Unrecognized words such as an app name may be carried as display hints only.
3. Precompute normalized fields and a token-to-topic lookup on catalog changes. Start with exact shortcut or exact title 100. Otherwise add 30 for a matching verb, 25 object, 20 direction, 15 phrase and up to 10 for distinct remaining term coverage. Count each signal once. Subtract 40 for contradictory direction. Allow at most 5 extra points for a compatible foreground/selection. Use word-match quality then stable ID for ties. Keep keyword-only partial hits available in Help. Treat negation or conflicting objectives as ambiguous.
4. Example “send this program to another desktop” → move + current app + workspace destination. “Bring it here” requires a remote selection. “Move to monitor two” must prefer monitor over workspace. Never interpolate inferred targets into commands. Ask the user to choose among valid targets.

## Prove it

Unit-test phrases, punctuation, reordered words, inflections, numerals, no input, duplicated words, mixed scripts, unknown words and contradictions. Test ambiguous “move”, “close”, “don't move” and “pin” with zero actions. Run S1 dev comparisons. Report failures by feature family. Keep typo tolerance and mixed search for S3.
