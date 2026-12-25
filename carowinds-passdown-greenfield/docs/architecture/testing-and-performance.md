# Testing and performance

Current-state guide — see [review baseline](../architecture.md).

Five production test projects cover Domain, Application, Infrastructure, Documents and UI. The deterministic suite runs `-c Release --filter "Category!=LiveSmoke"` per project, with Ui.Tests split into a mixed partition plus six real-window classes run alone (`OperationsCalendarViewTests`, `Phase15ERealWindowLayoutTests`, `RealWindowStartupTimingTests`, `SpellCheckNavigationLifecycleTests`, `Phase21DMathEditorWindowTests`, `Phase33PreviewWindowTests`); the commands are under [Deterministic test commands](#deterministic-test-commands) below. LiveSmoke is opt-in (Phase 37B added `NwsWeatherProviderLiveSmokeTests`: five read-only NWS requests). Weather tests use the committed `fixtures/weather/nws/` files or synthetic snapshots (`Ui.Tests/TestSupport/WeatherUiFixtures`, `FakeWeatherMonitor`) and make no network call; Phase 37C's real-window Weather card tests are a partial of `Phase15ERealWindowLayoutTests`. `tools/visual-fixtures` has `Dashboard37C-*` scenarios and `tools/perf-benchmarks` opt-in `weather` and (Phase 37F) `pdf-weather` benchmarks; `pdf-weather … <outDir>` also writes PDFium renders (colour and grayscale) of the PDF Weather Outlook scenarios and links the Documents test fixtures. Phase 37F PDF layout tests (`Documents.Tests/Associate/Weather`) compare every glyph's baseline with and without weather for all templates. Phase 37D adds Calendar Weather presentation and view-model tests (synthetic snapshots; request-count and subscription checks), real-window partials of `OperationsCalendarViewTests` (Calendar group) and `Phase15ERealWindowLayoutTests` (Settings checkbox), `Calendar37D-*`/`Settings37D-WeatherOutlook` visual-fixture scenarios and an opt-in `calendar-weather` benchmark. Phase 37E adds `Application.Tests/Weather/WeatherRequestVolumeSimulationTests`, which drive the real `WeatherMonitor` loop and coordinator on a virtual clock against a scripted provider and bound the NWS request count per running app (about 31 per hour in steady state, at most 37 with a non-reporting nearest station, about 12 while NWS fails; [Phase 37E](../phase37e-integrated-weather-pricing-release-readiness.md) §10). The [RC.14 readiness record](../releases/rc14-release-readiness.md) reports 5,893 passing deterministic tests and a 0-warning Release build; not rerun in the documentation review. No CI workflow exists in the repository; validation is run locally and recorded in phase/release records.

Repository guards (`tests/Carowinds.Passdown.Infrastructure.Tests/RepositoryGuards`, 31 tests, part of the normal Infrastructure partition; 21 added after RC.14, 10 in Phase 36B) check mechanically testable repository facts: the `src/` project graph equals the approved dependency table with no cycles and no Domain packages; migrations are numbered contiguously by their own `Version` and every one is registered in the Desktop composition root; the SQLite schema, latest migration and sync/draft/snapshot versions stated in [architecture.md](../architecture.md) and the persistence guide equal source; relative links and back-ticked paths in current documents, rules and skills resolve; archived documents still match their Git blobs; phase records newer than the rule carry both maintenance status lines from the [phase record template](../templates/phase-record-template.md); and (Phase 36B) real `Window`s are created only in the six run-alone Ui.Tests classes, which this guide's commands must list identically (and the local Claude Code `build-and-test` skill too, when a developer has it). They do not prove the prose is accurate, and the window check is pattern-based (`new Window`/`new MainWindow`, `.Show()`/`.ShowDialog()`). `tools/visual-fixtures` refuses a run of more than 48 captures in one process and stops above a 3,072 MB working set (both overridable per run; [README](../../tools/visual-fixtures/README.md)). Domain.Tests and Application.Tests additionally check assembly references. Use `tools/perf-benchmarks` and visual fixtures. Phase 34B/C resolved preview delay, price history repeated scans, redundant official requests, bitmap allocations and font/package overhead; do not reopen those without evidence. Remaining concerns include large Associate workspace, test hangs/font-stack exhaustion, Windows resource/printing measurements, UI-thread SQLite contention and sync-folder lock behavior. These are candidates or hypotheses, not confirmed current defects.

Windows verification harnesses outside the solution: `tools/updater-offline-stager` (Phase 27) and, pre-RC.15, `tools/pricing-retention-harness` — a disposable console tool for the `CarowindsTest`/`CarowindsTestB` test accounts (exact-name allowlist `TestAccountPolicy`, linked into Infrastructure.Tests and tested there) that drives the production dated-pricing sources, registration and SQLite repository with embedded synthetic fixtures and its own clock (no network, no system-clock change) for one past date; packaged separately by its `build-harness.sh`, never with the app. See [the fix record §11](../pre-rc15-post-closing-pricing-retention.md).

## Shared test runner

`tools/run-tests.sh` (macOS and Linux) runs the deterministic partitions of the commands below, one at a time. It builds once with `-nodeReuse:false`, so build processes do not stay in memory; tests with `--no-build`; ends a test that hangs for 60 seconds; and holds one lock for all checkouts and worktrees on the computer, because overlapping runs compete for memory and for the real Personal Sync lock.

- `tools/run-tests.sh all`: every partition. Required at phase close and before a release.
- `tools/run-tests.sh changed [<commit>]`: during development only, the partitions that edits since `<commit>` (default `HEAD`: uncommitted work) can affect. An unknown path selects everything, and `TestRunnerSelectionTests` checks the selection against the project references. It never replaces `all`.
- `tools/run-tests.sh guards`: repository guards and the private-key scan, for documentation-only work.
- `--dry-run` as the first argument prints the selection only.

It does not build the tools outside the solution; build those when they or the test support files they link change.

## Deterministic test commands

Run from the application directory (the folder containing `CarowindsPassdown.slnx`). These commands are the tracked source of truth; they need no Claude Code configuration.

Build once, first. The test commands use `--no-build`, so they test whatever was last built: run them only after this build succeeded, and build again after any edit.

```bash
dotnet build CarowindsPassdown.slnx -c Release
```

```bash
for p in Domain Application Infrastructure Documents; do
  dotnet test tests/Carowinds.Passdown.$p.Tests/Carowinds.Passdown.$p.Tests.csproj -c Release --no-build --filter "Category!=LiveSmoke"
done
```

The Ui.Tests commands stop a run in which a test makes no progress for 60 seconds and name that test (the slowest normal test takes about one second). Find the cause before running it again; an unchanged rerun hangs again.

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

A new real-window test joins one of the six classes as a `partial`; a new run-alone class must be added to `RealWindowPartitionGuardTests` and to both commands above together. `Category=LiveSmoke` tests contact official websites and are opt-in only, never a gate. Known hazards: kill a UI test host above about 3 GB (match `testhost` on the command line); never use `[MemberData]` in Ui.Tests; `tools/visual-fixtures` renders one scenario per process. Report per-partition counts against the latest phase or release record.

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
