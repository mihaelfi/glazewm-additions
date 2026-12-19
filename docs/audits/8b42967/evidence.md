# Release audit evidence

[Queue](README.md) · [Fix details](fixes.md) · [Ten synthetic probes](ReleaseAuditProbe.cs.txt)

## Scope

The running GlazeLauncher product version ended in `8b4296750803d1dc9cfa032e5e6439573c2f2770`, matching the checkout. Learning and open-windows-first were enabled. Automatic Help offers, duplicate combination and projects were off. Clipboard retention was enabled. No real search history, clipboard contents, private pages or personal ranking database were inspected. No install, live configuration edits or application restarts.

### Test results

| Component | Command in component directory | Outcome |
|---|---|---|
| Launcher | `dotnet test launcher.Tests -c Release --no-restore` at repository root | 1,864 passed before and after probes |
| Zebar | `npm test` in `zebar-cpu` | 45 passed |
| Collector | `cargo test --offline --quiet` in `zebar-cpu/native` | 56 passed |
| GlazeIndex | Same command in `indexer` | 54 passed, one ignored benchmark |
| Supervisor | Same command in `supervisor` | 6 passed |

Total 2,025 passed, counting the launcher once. The indexer's temporary named-pipe test initially hit sandbox access denial and passed outside it. Build warnings included a blocking operation in [TabCaptureTests](../../../launcher.Tests/TabCaptureTests.cs#L48) and a Rust incremental cache hard-link fallback.

PowerShell 7 ran [Smoke-Check.ps1](../../../installer/diagnostics/Smoke-Check.ps1) with `-NoLauncherUi -NoTestWindow -NoIndexFile`. All executed checks passed, including hotkeys, supervisor, GlazeWM workspace ownership, both bar placements, collector endpoints and readiness on three indexed drives. Chrome's host registration matched. Edge had no host registration here. This check does not verify extension version or focus, launcher UI, real keyboard behavior, test windows or file creation/deletion. The office PC, installer, external extension repositories and fresh installations were outside this run.

## Copilot

A test plugin on a new isolated pipe joined the Tabs provider as Edge. It pushed a Copilot tab. The real window provider received a synthetic GitHub Copilot desktop window. Four previous desktop picks for `cop` gave that query a learned winner.

| Typed | First | Second |
|---|---|---|
| `co` | Tab | Desktop |
| `cop` | Desktop | Tab |
| `copi`, `copil`, `copilo`, `copilot` | Tab | Desktop |

The existing [ranking suite](../../../launcher.Tests/RankingTests.cs#L181) also covers crowded sections and a displaced tab. Both paths passed. Follow up on the work PC by narrowing the launcher, typing and backspacing the same prefixes, pressing Down and Enter and checking the exact tab and profile. Test direct paste and a provider reconnect too. If a target is missing, distinguish a provider omission from ranking, section truncation and visibility before tuning scores.

## Help quality

[FeatureBenchmarkTests](../../../launcher.Tests/FeatureBenchmarkTests.cs) uses the displayed Help results with all features available and no selected item. This run had 58 features. Scores are counts of questions whose expected feature ranked first or in the first three.

| Set | First | First three |
|---|---:|---:|
| Shipped development questions | 180/180 | 180/180 |
| Shipped held-out paraphrases | 20/36 | 25/36 |
| Additional authored questions | 12/20 | 13/20 |

The older recorded 48-feature result was 22/36 first and 25/36 in the first three. The cause of the first-place difference has not been isolated. The current run measured Help rows at 0.121 ms median and 0.193 ms p95 on the warm fixture. This excludes drawing and input latency. With automatic offers exercised by the test, All offered Help on 6/36 held-out questions, all six correct, and on 0/44 ordinary controls. The fixture and examples below are synthetic. The 20 are a diagnostic set with author-chosen labels, not a blind usability study. Two prompts were clarified to distinguish the home pin and Remove from Recent. Retain new independent questions for future comparisons.

| Additional phrasing | Intended feature | First shown | Intended rank |
|---|---|---|---|
| how do I get this app onto my other display | `window.monitor` | Correct | 1 |
| move the app behind this box to desktop 2 | `window.move` | Correct | 1 |
| pull the other window to where I am | `window.bring` | `app.new` | Outside 3 |
| where did my Edge page go | `tab.find` | `tab.review` | Outside 3 |
| take me back to what I was doing | `window.recent` | `clipboard.part` | 2 |
| why is this result first | `search.ranking` | Correct | 1 |
| hide this item from recent | `search.forget` | Correct | 1 |
| can I give an app a shorter name | `search.alias` | Correct | 1 |
| keep this result on the home screen | `search.pin` | Correct | 1 |
| can I get just the zip files | `file.extension` | Correct | 1 |
| show me the newest downloads first | `file.sort` | Correct | 1 |
| only search the folder I have open | `file.inside` | `file.location` | Outside 3 |
| how can I make the search box wider | `settings.width` | `app.find` | Outside 3 |
| set a countdown for lunch | `bar.timer` | Correct | 1 |
| which app is eating my memory | `bar.memory` | Correct | 1 |
| open the window using all this CPU | `bar.process` | `app.new` | Outside 3 |
| get the text I copied a minute ago | `clipboard.find` | `clipboard.part` | Outside 3 |
| paste without the fonts | `clipboard.plain` | Correct | 1 |
| go from a pull request to my code | `tab.review` | Correct | 1 |
| get all my project windows back | `project.resume` | `window.recent` | Outside 3 |

## Replay

[ReleaseAuditProbe.cs.txt](ReleaseAuditProbe.cs.txt) is a snapshot of the test source, kept outside the regular suite. In a disposable checkout of `8b42967`, copy it to `launcher.Tests/ReleaseAuditProbe.cs` if that path is unused. Run the following from the repository root after the normal build.

```powershell
dotnet test launcher.Tests -c Release --no-restore --filter "FullyQualifiedName~ReleaseAuditProbe" --logger "console;verbosity=detailed"
```

All ten probes passed against this revision. Several intentionally assert the undesirable behavior. For each fix, move the relevant scenario into a permanent test with the desired assertion first. Split the positive Copilot ordering test from its private-item persistence assertion. The vocabulary probe prints results for review. The project openers are fakes and the SQLite failure is confined to a temporary test database.
