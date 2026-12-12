# W1 · Search inside the Explorer folder from #

[Task order](README.md) · Depends on [D3](d3-help.md), [R2](r2-file-cache.md), [R3](r3-file-order.md) · Area guides [launcher](../launcher.md), [indexer](../indexer.md)

**Walkthrough.** Open the launcher over Explorer. Choose `#` → **Search inside this folder**. Show Files with a removable folder label, an editable query and the captured folder path in its tooltip. Enter on the action prepares search. It never opens the first file.

## Build

- Reuse `FrontWindow.cs`, `ActionKits.cs`, `PathRows` in `PathSearchProvider.cs` and `IndexClient.SearchInAsync`. Register a Help topic. Offer only for a resolved filesystem directory. Recheck it before entering. Never interpret a shell location or selected filename as a directory.
- Represent the root separately from user text. Restrict results to descendants by path component. Preserve the existing index's recursion, filters, sorting, exclusions and network policy. Empty text shows the folder's normal browse view. Scope the cache by root, filter and generation. A slow response from a previous root must never appear.
- Remove the label to expand to Files with the same text. Back from the scoped view restores the action menu. Switching scope clears the root. Escape through the existing navigation stack. For an offline index, show a reason and offer ordinary folder browsing. Never silently broaden.

## Prove it

Test spaces, Unicode, a drive root, sibling directories `src` and `src2`, an excluded subtree, an unavailable share, Explorer navigation after capture, folder deletion, an old response after unscoping and sort changes. Compare against a whole-index search with the same filename in two roots.
