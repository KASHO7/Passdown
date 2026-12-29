# Testing and performance

Current-state guide — see [review baseline](../architecture.md).

Five production test projects cover Domain, Application, Infrastructure, Documents and UI. The deterministic suite runs `-c Release --filter "Category!=LiveSmoke"` per project, with Ui.Tests split into a mixed partition plus six real-window classes run alone (`OperationsCalendarViewTests`, `Phase15ERealWindowLayoutTests`, `RealWindowStartupTimingTests`, `SpellCheckNavigationLifecycleTests`, `Phase21DMathEditorWindowTests`, `Phase33PreviewWindowTests`); the commands are under [Deterministic test commands](#deterministic-test-commands) below. LiveSmoke is opt-in (Phase 37B added `NwsWeatherProviderLiveSmokeTests`: five read-only NWS requests). Weather tests use the committed `fixtures/weather/nws/` files or synthetic snapshots (`Ui.Tests/TestSupport/WeatherUiFixtures`, `FakeWeatherMonitor`) and make no network call; Phase 37C's real-window Weather card tests are a partial of `Phase15ERealWindowLayoutTests`. `tools/visual-fixtures` has `Dashboard37C-*` scenarios and `tools/perf-benchmarks` opt-in `weather` and (Phase 37F) `pdf-weather` benchmarks; `pdf-weather … <outDir>` also writes PDFium renders (colour and grayscale) of the PDF Weather Outlook scenarios and links the Documents test fixtures. Phase 37F PDF layout tests (`Documents.Tests/Associate/Weather`) compare every glyph's baseline with and without weather for all templates. Phase 37D adds Calendar Weather presentation and view-model tests (synthetic snapshots; request-count and subscription checks), real-window partials of `OperationsCalendarViewTests` (Calendar group) and `Phase15ERealWindowLayoutTests` (Settings checkbox), `Calendar37D-*`/`Settings37D-WeatherOutlook` visual-fixture scenarios and an opt-in `calendar-weather` benchmark. Phase 37E adds `Application.Tests/Weather/WeatherRequestVolumeSimulationTests`, which drive the real `WeatherMonitor` loop and coordinator on a virtual clock against a scripted provider and bound the NWS request count per running app (about 31 per hour in steady state, at most 37 with a non-reporting nearest station, about 12 while NWS fails; [Phase 37E](../phase37e-integrated-weather-pricing-release-readiness.md) §10). The [RC.14 readiness record](../releases/rc14-release-readiness.md) reports 5,893 passing deterministic tests and a 0-warning Release build; not rerun in the documentation review. No CI workflow exists in the repository; validation is run locally and recorded in phase/release records.

Repository guards (`tests/Carowinds.Passdown.Infrastructure.Tests/RepositoryGuards`, 31 tests, part of the normal Infrastructure partition; 21 added after RC.14, 10 in Phase 36B) check mechanically testable repository facts: the `src/` project graph equals the approved dependency table with no cycles and no Domain packages; migrations are numbered contiguously by their own `Version` and every one is registered in the Desktop composition root; the SQLite schema, latest migration and sync/draft/snapshot versions stated in [architecture.md](../architecture.md) and the persistence guide equal source; relative links and back-ticked paths in current documents, rules and skills resolve; archived documents still match their Git blobs; phase records newer than the rule carry both maintenance status lines from the [phase record template](../templates/phase-record-template.md); and (Phase 36B) real `Window`s are created only in the six run-alone Ui.Tests classes, which this guide's commands must list identically (and the local Claude Code `build-and-test` skill too, when a developer has it). They do not prove the prose is accurate, and the window check is pattern-based (`new Window`/`new MainWindow`, `.Show()`/`.ShowDialog()`). `tools/visual-fixtures` refuses a run of more than 48 captures in one process and stops above a 3,072 MB working set (both overridable per run; [README](../../tools/visual-fixtures/README.md)). Domain.Tests and Application.Tests additionally check assembly references. Infrastructure.Tests turn off the forced disk flush of `AtomicFileWriter` for their own process (`TestSupport/TestDiskFlush`; the application always flushes, checked by `AtomicFileWriterDurabilityTests`), because it can take half of a write-heavy test run on a Mac. Use `tools/perf-benchmarks` and visual fixtures. Phase 34B/C resolved preview delay, price history repeated scans, redundant official requests, bitmap allocations and font/package overhead; do not reopen those without evidence. Remaining concerns include large Associate workspace, test hangs/font-stack exhaustion, Windows resource/printing measurements, UI-thread SQLite contention and sync-folder lock behavior. These are candidates or hypotheses, not confirmed current defects.

Windows verification harnesses outside the solution: `tools/updater-offline-stager` (Phase 27) and, pre-RC.15, `tools/pricing-retention-harness` — a disposable console tool for the `CarowindsTest`/`CarowindsTestB` test accounts (exact-name allowlist `TestAccountPolicy`, linked into Infrastructure.Tests and tested there) that drives the production dated-pricing sources, registration and SQLite repository with embedded synthetic fixtures and its own clock (no network, no system-clock change) for one past date; packaged separately by its `build-harness.sh`, never with the app. See [the fix record §11](../pre-rc15-post-closing-pricing-retention.md). `tools/placement-sync-check` (Phase 43D2B, engine, console) and `tools/placement-sync-preview` (Phase 43D3, the real comparison, review and restore screens over simulated computers; since Phase 43D3A also combining locations and the ordinary Placement section after an interrupted restore) work only in a new temporary folder with synthetic names. The simulated computers are `PlacementSyncLab` in Ui.Tests/TestSupport, shared with the UI tests and `tools/visual-fixtures` (`P43D3`). See [Phase 43D3](../phase43d3-placement-initial-sync-conflict-resolution.md).

Phase 43D4 adds `tools/perf-benchmarks placement-sync-coordinator <scratch> [rounds]` (Placement Sync start off/on, passes, publication, incoming change, live refresh of an open Day, closing; synthetic, real files) beside `placement-sync` and `placement-sync-workflow`. Its tests run in the normal partitions: `Phase43D4CoordinatorTests` (Application; a manual delay seam and test clock, no sleeps), `Phase43D4PlacementSyncIntegrationTests` (Infrastructure, with the opt-in source guard), the Ui.Tests classes `Phase43D4PlacementLiveRefreshTests`, `Phase43D4PlacementSyncSettingsTests`, `Phase43D4ReceivedChangesTests`, and two real-window tests in `Phase15ERealWindowLayoutTests` (run alone).

Phase 43D4A: the `Phase43D4A…` classes run in the normal partitions (Application, Infrastructure `Placement/Sync`, Ui.Tests; shutdown under `Startup`). `tools/placement-sync-check` is version 5 with 16 checks (15 leftover temporary files, 16 a restore no backup can finish), `tools/placement-sync-preview` has 16 scenarios (13–16 the dangerous cases), `tools/visual-fixtures` has 16 `P43D4A-*` scenarios, and the coordinator benchmark also measures the corrections and the recovery. `TestSupport/UiThreadPump` runs a view model's work on one thread, as the app does; without it two of its tasks can run at once in a test.

## Shared test runner

`tools/run-tests.sh` is the authoritative way to build and test on macOS and Linux, and the way to run every other heavy command. It is not a new set of tests: it runs the partitions listed under [Deterministic test commands](#deterministic-test-commands).

| Command | Use |
|---|---|
| `tools/run-tests.sh all --clean` | Every partition after a complete rebuild. Required at phase close and before release preparation. |
| `tools/run-tests.sh changed [<commit>]` | During development only: what edits since `<commit>` (default `HEAD`, uncommitted work) can affect. |
| `tools/run-tests.sh only <Class[.Method]>...` | While working on one test or class: finds and builds its test project, runs each class in its own process and ends a test without progress after 60 seconds. Proves nothing about other tests. |
| `tools/run-tests.sh guards` | Repository and instruction guards and the private-key scan, after every documentation or instruction edit. |
| `tools/run-tests.sh locked <build\|test\|render\|package\|other> -- <command>` | Any other heavy command: tools outside the solution, `tools/visual-fixtures`, `tools/perf-benchmarks`, packaging. |
| `tools/run-tests.sh status` | Whether a complete passing run is on record for the current source, and recent records. |

**Selection.** Shared projects select every partition that references them; project files, build configuration, the runner itself, files outside the application folder and unknown paths select everything. `TestRunnerSelectionTests` compares the selection with the real project references. A targeted run is labeled PARTIAL and never replaces a complete one. With nothing changed the command fails instead of appearing to pass.

**When a complete result still stands.** Only when `status` says so. It compares the content of all tracked and new files, the SDK and the system, so committing the same content changes nothing. Only prose (`.md`) under `docs/` is left out; this guide, the specification, `CLAUDE.md`, rules and skills count, because they define validation. After any documentation edit the guards still run. A release always validates its exact commit again.

**One heavy command at a time.** One lock per computer and user covers all checkouts, worktrees and sessions. It is held by the runner and everything it started, so it is released when all of that has ended, also after a crash; there is no stale lock to remove. Never delete the lock file. Cancelling stops the started processes and is recorded. A command that cannot get the lock within 30 minutes (`CAROWINDS_TEST_LOCK_WAIT`, seconds) runs nothing and exits with 75. Limits of this protection:

- It works between commands that use the runner. A bare `dotnet`, `pwsh` or IDE build, and the running app, are not held back.
- It does not cover other user accounts, other computers or Windows. On Windows use the commands below, one at a time.
- A test that makes no progress for 60 seconds is ended. A build or `locked` command has no time limit.
- A process that deliberately detaches itself and closes its files leaves the lock.

**Compute records.** The runner adds one line per step to `~/.cache/carowinds-passdown/compute.tsv` (newest 500 lines, about 50 KB): UTC time, run, kind (`full`, `targeted`, `locked`), step, result (`passed`, `failed`, `timeout`, `cancelled`, `interrupted`, `source-changed`), seconds, peak resident MB of the largest process, source fingerprint, and whether the step had already passed for the same source. It holds no paths, names, commands or test output, and nothing is sent anywhere. There is no background process; the system's `time` command supplies the memory figure, which leaves out compressed memory. Step logs, which do contain paths, stay beside it and are overwritten by the next run; the last failure of each step is kept.

**Separate storage.** Tests never use the app's real data folder. Every default place comes from `AppPaths`; `TestStorage` in Infrastructure.Tests and Ui.Tests replaces it with a new temporary folder per process before anything else runs, also when a test is started from an IDE. Asking after a path was used is an error. `TestStorageTests` checks every default place, that each test project which can reach them does this, and that the app never does. In addition the runner points the system's folder for app data to `artifacts/test-user-home` (macOS and Linux; Windows has no such setting, there `TestStorage` alone protects). A new default place belongs in `AppPaths`.

After editing the runner, run `tools/run-tests.selftest.sh` (about 15 seconds, no builds).

**Continuations in Ui.Tests.** No Avalonia loop runs in the tests, so nothing empties the dispatcher's queue. `HeadlessTestSetup` therefore gives the thread it ran on its former synchronization context back; otherwise a test that xUnit runs on that thread waits for ever at the first await of real background work. This hang was reproduced and corrected on 2026-12-29 and is the likely cause of the stopped mixed Ui runs of 2026-12-24 and 2026-12-26 ([record](../rc18-final-corrections.md)). A test that needs the app's one-thread behaviour uses `UiThreadPump`. If a run stops again, keep `last-failure-ui-mixed.log`: it is then a new finding.

## Storage and backup

Temporary copies, memory dumps, `tools/storage-report.py` and the project backup: [storage-and-backup.md](../storage-and-backup.md). At most two temporary built copies at a time; no memory dumps and no deletion without the owner's approval.

## Deterministic test commands

Run from the application directory (the folder containing `CarowindsPassdown.slnx`). This is what the shared runner executes. Use the commands directly only on Windows; for a single class use `only`. They need no Claude Code configuration.

Build once, first. The test commands use `--no-build`, so they test whatever was last built: run them only after this build succeeded, and build again after any edit.

```bash
dotnet build CarowindsPassdown.slnx -c Release
```

```bash
for p in Domain Application Infrastructure Documents; do
  dotnet test tests/Carowinds.Passdown.$p.Tests/Carowinds.Passdown.$p.Tests.csproj -c Release --no-build --filter "Category!=LiveSmoke"
done
```

The Ui.Tests commands stop a run in which a test makes no progress for 60 seconds and name that test (the slowest normal test takes about one second). Record a hang even when a rerun passes: an intermittent hang is still open.

Ui.Tests mixed partition (the six real-window classes excluded):

```bash
dotnet test tests/Carowinds.Passdown.Ui.Tests/Carowinds.Passdown.Ui.Tests.csproj -c Release --no-build --blame-hang-timeout 60s --blame-hang-dump-type none --filter "Category!=LiveSmoke&FullyQualifiedName!~.OperationsCalendarViewTests.&FullyQualifiedName!~.Phase15ERealWindowLayoutTests.&FullyQualifiedName!~.RealWindowStartupTimingTests.&FullyQualifiedName!~.SpellCheckNavigationLifecycleTests.&FullyQualifiedName!~.Phase21DMathEditorWindowTests.&FullyQualifiedName!~.Phase33PreviewWindowTests."
```

The six real-window classes, each run alone:

```bash
for c in OperationsCalendarViewTests Phase15ERealWindowLayoutTests RealWindowStartupTimingTests SpellCheckNavigationLifecycleTests Phase21DMathEditorWindowTests Phase33PreviewWindowTests; do
  dotnet test tests/Carowinds.Passdown.Ui.Tests/Carowinds.Passdown.Ui.Tests.csproj -c Release --no-build --blame-hang-timeout 60s --blame-hang-dump-type none --filter "FullyQualifiedName~.$c."
done
```

Repository guards only (seconds; the mechanical part of a documentation-only check):

```bash
dotnet test tests/Carowinds.Passdown.Infrastructure.Tests/Carowinds.Passdown.Infrastructure.Tests.csproj -c Release --filter "FullyQualifiedName~.RepositoryGuards."
```

`tools/perf-benchmarks folder-check <scratch folder> <season|seasons|large>` measures the check of the finalized files in the sync folder, and `folder-check-processes <scratch folder>` runs it in several processes at once; `tools/visual-fixtures` renders its screens as `FC-…` and those of "Send Again" as `FR-…`.

A new real-window test joins one of the six classes as a `partial`; a new run-alone class must be added to `RealWindowPartitionGuardTests` and to both commands above together. `Category=LiveSmoke` tests contact official websites and are opt-in only, never a gate. Known hazards: the UI test host has a 2 GB managed-memory limit (`System.GC.HeapHardLimit` in the Ui.Tests project, checked by `TestHostMemoryLimitTests`), so the known headless text runaway (a blank line in a realized, wrapping `TextBox`, or a `LineBreak` inline) fails with an `OutOfMemoryException` naming the test instead of filling the computer. Fix the test; do not raise the limit. It does not cover native memory: still stop a UI test host whose *footprint* passes about 3 GB (`footprint <pid>`, matching `testhost` on the command line; `ps` RSS leaves out compressed and swapped memory); never use `[MemberData]` in Ui.Tests; `tools/visual-fixtures` renders one scenario per process. Report per-partition counts against the latest phase or release record.

## Evidence and detailed implementation records

- [release-manifest.md](../release-manifest.md)
- [phase34a-repository-performance-audit.md](../phase34a-repository-performance-audit.md)
- [phase34b1-preview-responsiveness.md](../phase34b1-preview-responsiveness.md)
- [phase34b2-general-performance-optimization.md](../phase34b2-general-performance-optimization.md)
- [phase34c-repository-cleanup.md](../phase34c-repository-cleanup.md)
- [phase35f-operational-notes-history-settings.md](../phase35f-operational-notes-history-settings.md)
- [phase35g-final-uiux-polish-readiness.md](../phase35g-final-uiux-polish-readiness.md)
- [phase36a-current-architecture-technical-debt-audit.md](../phase36a-current-architecture-technical-debt-audit.md)
- [phase36b-test-infrastructure-reliability.md](../phase36b-test-infrastructure-reliability.md)
- [releases/rc14-release-readiness.md](../releases/rc14-release-readiness.md)
