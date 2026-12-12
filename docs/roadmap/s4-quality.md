# S4 · Check the whole search journey before learning

[Task order](README.md) · Depends on [S3](s3-offers.md) · Area guides [launcher](../launcher.md)

**Goal.** Separate retrieval, ranking, selection and action failures before promising improvements from learning. This is a test harness and an implementation checkpoint. Reuse `SearchPerfTests`, `RankingTests`, fake plugins, `IndexClientTests` and the snapshot/UI Automation checks. No production telemetry.

## Scenarios

1. From All, test a short app query, an alias, a matching file delayed by 40 ms and a simulated provider timeout. Capture the ordered IDs, the selected ID at Enter and the outcome. Record missing candidate, wrong rank, wrong selection and failed action as separate reasons.
2. From Help, test a paraphrase, a misspelling, a disabled feature, no eligible front window, and a missing plugin. The only route is a preview or instructions until an explicit user choice. Check Back and cancellation. Test `#` and `!` in All separately.
3. Repeat the D2 narrow layout checks with the actual Help text. Verify keyboard and screen reader announcements for the selected topic, unavailable state, target label and Back. No duplicate reading on data refresh.
4. Run S1 and the normal test suite on the same build. Record paired latency, any ordinary-search regression, stale selection and task success counts. Include the D5 human trial status even if still pending.

## Decision

Fix correctness failures in the owning task before promoting automatic suggestions. If discovery is sound but All is noisy, ship dedicated Help with automatic offers off. Save a short baseline in the launcher change log including the fixture commit. Identify whether each remaining miss needs better vocabulary, a new route or a missing provider. Never broaden result matching just to improve benchmark scores.
