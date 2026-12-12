# R1 · Give real results priority over an automatic hint

[Task order](README.md) · Depends on no other task · Area guides [launcher](../launcher.md)

**Reproduce first.** In Files with a cold cache, type `*.zip sort:modified`. The only initial row can be “Try `**.zip` …”. Return two ZIP files after 40 ms. The hint moves below the files but stays selected. Even after three seconds it looks manually selected. Enter rewrites the query. This also affects ordinary multiword queries.

## Implement

1. In `Search.cs` suppress `LooseSuggestionRow` in Files. GlazeIndex already accepts any order. Suppress the corresponding footer hint in `MainWindow.Search.cs` too. Keep support for manually typed `*` and `*.zip`. In All skip suggestions on structured file filters, retain the existing threshold on ordinary words.
2. In `MainWindow.Search.cs`, `SelectionHold.cs` and `MainWindow.Input.cs` track selection origin per query and scope. Explicit navigation means a user moved the selection, even back to index zero. Rebinding, scroll and asynchronous refresh never count. If the prior row was an automatically selected loose suggestion and a real selectable result arrives, select the first real result. A user-selected hint remains selected while present.
3. Keep the existing 300 ms hold on a concrete first result. Keep a manually chosen surviving ID indefinitely. If the ID vanishes, choose the first selectable result and disarm confirmation. Keep headers and `NotDefault` behavior. Execute the displayed row without reranking at Enter.

## Prove it

- Add a pure transition test constructing actual rows through `SearchEngine`. Cover All and Files, 0/1/2/3 hits, 40/299/300/301 ms, a second late refresh, arrows back to first, and a changed query. Extend `RankingTests` and selection tests. Use supplied elapsed times.
- Check a delayed plugin above a concrete app, calculator pin, no results, a hidden provider and an armed destructive row. No new automatic action or confirmation transfer.
- Live check with a disposable multiword filename and a cold search. Confirm both highlight and Enter. Leave file cache changes to R2.
