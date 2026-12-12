# R3 · Honor file sort modes through the launcher

[Task order](README.md) · Depends on [R2](r2-file-cache.md) · Area guides [launcher](../launcher.md), [indexer](../indexer.md)

**Reproduce.** In Files, supply Z.zip (larger and newer) then A.zip, with score zero on both. Test `*.zip`, `*.zip sort:size` and `*.zip sort:modified`. The final rows currently put A first. The index sorts by a separate key and sends relevance in `score`.

## Implement

1. Let `indexer/src/search.rs` remain the authority on effective sort, including `sort:date` and size by default for filter-only searches. Expose that decision without duplicating query parsing across the two Rust response paths. Add an optional `effectiveSort` string to the reply in `indexer/src/api.rs`. Values are `score`, `size`, `modified`. Keep the compact tab-delimited request and JSON request working.
2. Read the optional field in `IndexClient.cs`. For older indexes recognize unquoted explicit sort tokens and simple filter-only requests using the existing grammar. Otherwise retain relevance. Document both mixed-version combinations.
3. In `FileSearchProvider.cs` carry the returned ordinal on sorted hits. In `Search.cs` merge that ordered subsequence into the file slots **before** section truncation and top-hit extraction. Give the group a common relevance class for interleaving. Avoid a special pairwise comparator that can create comparison cycles. Preserve the relative order of other sources, exact explicit aliases, duplicate removal, and the original provider ordinal for ties. In Files show size or local modification date and the active mode. Cover folder-scoped index rows in `PathSearchProvider.cs` too.

## Prove it

Rust tests verify metadata and order on both transports. Launcher fake-pipe tests cover the three examples, ties, quoted paths, several words, reversed name order, old replies, a heavily used small file, folders and a section smaller than the result set. Verify the same subsequence in All, Files and scoped folder search. Normal name queries still use frecency. Check folder-browse Ctrl+S separately, with no behavior change.
