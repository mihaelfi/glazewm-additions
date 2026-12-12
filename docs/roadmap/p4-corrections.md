# P4 · Learn from corrections and personal vocabulary

[Task order](README.md) · Depends on [P1](p1-local-learning.md), [S3](s3-offers.md) · Area guides [launcher](../launcher.md)

**Two explicit choices.** A repeated correction from Release Notes to Release Pipeline can become a workspace preference. A search for “sticky window” followed by opening Keep on top in Help can become a personal phrase. Both require an editable confirmation.

## Candidate generation

- Within one session keep a bounded memory-only map of at most 32 eligible short phrases (2–32 characters, at most four ordinary words). Exclude pasted text, numbers that look sensitive, paths, URLs, clipboard, env, remote plugin text and private/unknown contexts. Expire after 30 minutes, on pause and at exit. Never send phrases to logs or the aggregate store.
- Count deliberate keyboard or mouse movement away from a settled higher-ranked option, followed by success. Exclude a late default replacement, missing candidate, scope change, automated focus or rapid corrective undo. Require the same correction three times with no competing selection for that phrase. For a Help miss allow an explicit “Remember these words” after the user finds the intended topic in the same Help visit. Never guess from unrelated later actions.
- Present “Prefer … on this workspace” for stable app IDs or already saved aliases, and “Use these words in Help” for catalog IDs. Show exact words, scope and target. Let the user edit, cancel or remove. Check existing aliases, reserved syntax and provider availability. Validate collisions case-insensitively. Keep multiword Help phrases separate from the single alias validator.
- Store accepted, readable mappings only under explicit user settings. Precedence is explicit syntax, exact existing aliases, exact literal names, accepted preferences among eligible matches, ordinary ranking. Respect hidden providers, unavailable targets and index exclusions. Never resurrect an item solely from a stored path. No automatic launches. A Help mapping always lands on the topic.

## Prove it

Cover two workspaces, a missing target, disabled plugin, ambiguous names, existing alias, a private phrase, dismissal, reset and restart. Check an accidental choice creates nothing, context changes invalidate a proposal, and every stored mapping is visible and removable. No automatic ranking adjustment ships here.
