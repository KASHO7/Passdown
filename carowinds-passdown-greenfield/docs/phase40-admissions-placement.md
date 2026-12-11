# Phase 40 — Admissions Placement

## Decision and baseline

| Item | Value |
| --- | --- |
| Approval | Product owner, 2026-12-10, in conversation: approved the Admissions Placement plan, with these conditions: keep the history to refer back to (no expiry, replacing the proposed 90 days); create a checkpoint so the feature can be reverted; match the current UI/UX; the picture should keep the Excel sheet's ethos but be better. |
| Branch | `feature/admissions-placement`, created from `df60b38` |
| Revert point | Local branch `checkpoint/pre-admissions-placement` at `df60b38` (Phase 39 commit). Reverting the feature means returning to this branch; the placement file `admissions-placement.json` is then simply never read. |
| Source baseline | `df60b38` (Phase 39: Morning Message for team leads); the first (overlay) version is committed as `3378235` on this branch and is the baseline of the redesign |
| Redesign approval | Product owner, 2026-12-10, after testing the first version on the Windows VM ("it works on the vm"): copy the picture with the Morning Message instead of a table; plan by a zoomed-out view rather than day by day; keep park hours in view; show every location so the picture does not look incomplete; move Placement next to Passdown, Calendar and History with navigation and UI in mind. Answers to the follow-up questions: keep the current picture style ("we can worry about it later"); include a Month view; commit the first version first (done, `3378235`). |
| Dirty-tree caveat | `docs/phase38a-github-repository-file-audit.md` was already staged (unrelated Phase 38A work) and is not part of this phase |
| Version | `0.1.0-rc.15` unchanged (nothing bumped, tagged, pushed or published) |
| Schemas | SQLite 18, Draft 4, Snapshot 2, Sync 1 — all unchanged; no migration |

## Scope implemented

Spec: `AGENT_BUILD_SPEC.md` §4.1 item 12, §4.4, §22.15, §24.4, §24.6, §24.8 and §24A (§24A.2 rewritten for the redesign).

### Current (redesign)

- **Navigation:** Placement is a sidebar section directly after Passdown (roster icon, "Placement section" accessible name, tooltip when the sidebar is collapsed). The Associate Actions entry and the overlay are removed. The section opens on Week view of the current week the first time and keeps its view and date when you come back; its dates never change the Passdown date, draft or autosave, and nothing is fetched online.
- **Week (default):** locations down, Monday–Sunday across; type Open / Close straight into the cells (sheet-like fields that show their border on hover and focus), with a small Closed tick per cell. Each day header shows the date and cached park hours ("Park closed", hours, or "Hours not checked") and opens Day view. Spots still to fill on open days are tinted and counted in words ("13 spots still to fill this week." / "Every open day is filled."). A name placed twice on one shift is outlined and listed per date ("— Thu 10: …"). **Copy week to next week** lives here.
- **Day:** the editor for one date beside the picture preview; the bar shows the park hours and Avenue / North Gate times. **Copy from previous** and **Copy Picture** live here.
- **Month:** a calendar of every date's hours with a status chip — All set, N spots to fill, Not started, Planned (park-closed date with a placement) — today highlighted; a date opens its week.
- Period bar: ‹ period › with a Today / This week / This month jump and a badge (Tomorrow, Next week, Planned ahead, Past month…) shown only when it adds something.
- **Picture:** same style (owner decision; restyle deferred) but every shown location is listed in order: closed locations greyed with "Closed", unplaced ones with "—", the Breaker / Float row always present, a hidden location only when it has names.
- **Morning Message:** **Include placement picture** (default on) shows the picture beside the preview and embeds it in **Copy Formatted** (HTML `<img>` data URI, 600 px, under DAP/Placement). Copy Plain Text leaves it out and the preview says so. **Copy Picture** copies the picture alone as a fallback. The placement table is gone.
- Edit locations and Import from Excel… are in the section header and work as before.

### First version (commit `3378235`, superseded)

An overlay opened from Associate → Actions → Placement… with one date at a time, a picture that left out closed and empty locations, and a placement table (HTML table / plain lines) in the Morning Message. Its grid, duplicate warning, Copy from previous, Copy week, Edit locations, Excel import and file format carry over unchanged.

Out of scope (spec §24A.9): sync, sharing, scheduling rules, auto-assignment, editing past years' sheets, writing back to Excel.

## Implementation

| Layer | Files |
| --- | --- |
| Application | `Placement/PlacementModels.cs` (models, defaults, `IPlacementStore`), `Placement/PlacementImport.cs` (`IPlacementWorkbookReader`, `PlacementLocationMatcher`), `Placement/IImageClipboardWriter.cs`; `MorningMessage/MorningMessageContent.cs` (`IncludePlacement`) |
| Infrastructure | `Placement/FilePlacementStore.cs`, `Placement/XlsxPlacementWorkbookReader.cs`; `Clipboard/WindowsFormattedClipboardWriter.cs` (image write, `DibPayload`); `Preferences/FileMorningMessageStore.cs` |
| Documents | `Placement/PlacementTable.cs` (every shown location, `IsClosed`), `Placement/PlacementImageRenderer.cs` (closed / empty rows, Breaker row always); `MorningMessage/MorningMessageDocument.cs` (`MorningMessagePlacementPicture`), `MorningMessageBuilder.cs` (picture notice), `MorningMessageRenderers.cs` (`<img>` data URI; plain text skips it) |
| Desktop | `ViewModels/PlacementViewModel.cs` (section: modes, periods, activation, saving), `ViewModels/PlacementDayEditor.cs` (one date's editable state), `ViewModels/PlacementRowViewModels.cs` (week, breaker-row and month-day view models), `Views/PlacementView.axaml(.cs)`, `Services/PlacementServices.cs` (`PlacementHours`, `PlacementHoursSource`), `Converters/PngBytesToBitmapConverter.cs`; `MainViewModel` (`AppSection.Placement`, activation, `FlushPendingEditsAsync`), `MainWindow.axaml` (nav item, section host), `Themes/PassdownTokens.axaml` (`PassdownPlacementIconGeometry`), `AssociateViewModel` (picture loader for the Morning Message), `MorningMessageViewModel` / `MorningMessageView.axaml` (picture, Copy Picture), `AssociateView.axaml` (Placement… removed), `App.axaml.cs` (DI, shutdown flush) |
| Tests | `Documents.Tests/Placement/PlacementTableTests.cs`, `Documents.Tests/MorningMessage/MorningMessageBuilderTests.cs` (picture), `Infrastructure.Tests/Placement/PlacementInfrastructureTests.cs`, `Ui.Tests/PlacementViewModelTests.cs` (rewritten for the section); `Phase35DShowsNotesPolishTests` and `Phase35BPassdownWorkspaceTests` back to 12 Actions items; `MainViewModelNavigationTests` lists `Placement` |
| Tools | `tools/visual-fixtures/Phase40Fixtures.cs` (synthetic week with gaps) and `P40-*` scenarios |

Privacy: placement names are never logged (only exception types), fixtures and tests use synthetic names only, the store is local and outside the sync folder, and typed text is HTML-encoded in the formatted copy. The real workbook was read during development only by a scratch tool that printed counts; no names were recorded.

## Validation

### Automated (macOS, not Windows validation)

**Redesign**, 2026-12-10: clean Release build (`--no-incremental`) 0 warnings, 0 errors. Deterministic partitions (`Category!=LiveSmoke`):

| Partition | Passed |
| --- | --- |
| Domain | 504 |
| Application | 1,531 |
| Infrastructure | 1,500 |
| Documents | 669 |
| UI mixed | 2,197 |
| OperationsCalendarViewTests | 35 |
| Phase15ERealWindowLayoutTests | 162 |
| RealWindowStartupTimingTests | 2 |
| SpellCheckNavigationLifecycleTests | 7 |
| Phase21DMathEditorWindowTests | 4 |
| Phase33PreviewWindowTests | 63 |
| **Total** | **6,674**, 0 failed (6,660 after the first version; +14 net) |

The first redesign run found failures caused by this change, all fixed in it: the shell-navigation guards (`Phase22BShellNavigationTests`, and `Phase15ERealWindowLayoutTests`, which now give the real-window shell a Placement section with an in-memory store and find History / Settings by name instead of position) now list the seventh destination. A Week-view bug was found and fixed while writing tests: a hidden location's row counted as unfilled. `CompositionRootTests` now checks that the app's `MainViewModel` receives the singleton Placement section.

LOCALTEST package (local only, not a release): `artifacts/local-test/RC16-Phase40b-LOCALTEST/LOCAL-ONLY-RC16-Phase40b-LOCALTEST-win-x64.zip`, displayed version `0.1.0-rc.16-LOCALTEST.phase40b`, SHA-256 `bf9573cc38d1ef27703d287c6b3e775e0a10adcc8ef1fed94dfe22e352433dfa`, 308 files, release-content validation passed.

Visual check (headless Skia, 1280×860, Light and Dark; not Windows DPI evidence): `P40-Week`, `-Week-Empty`, `-Week-Duplicate`, `-Day`, `-Month`, `-Locations`, `-SidebarCollapsed`, `-MorningMessage`. Changes after the first render: Week cells made sheet-like (no field borders until hover or focus, smaller Closed tick) because names were cut off; the period badge is hidden when it only repeats the jump button; Not started uses a neutral chip so it differs from "N spots to fill"; the Morning Message picture label says where Copy Formatted puts it.

**Test hang found after the redesign (2026-12-11, test-only fix):** `PlacementViewModelTests.MorningMessage_CopyPicture_OffWindows_SaysSo_AndNeverTouchesTheDraft` and `MorningMessage_CopyFormatted_CarriesThePicture_PlainTextDoesNot` hung forever when run on their own (they passed inside the UI mixed partition). It reproduces at `63290e4`.

- **Cause:** a test harness problem, not an app deadlock. The assembly's module initializer (`HeadlessTestSetup`) sets Avalonia up on whichever xUnit thread first loads the assembly. When one test runs alone, that is the test's own thread, so the test runs on Avalonia's UI thread under `AvaloniaSynchronizationContext`, wrapped by xUnit's `AsyncTestSyncContext`. These are the only two tests that put the real QuestPDF placement render (`PlacementImageRenderer.RenderPng`) behind `MorningMessageViewModel.LoadPlacementAsync`'s `await Task.Run(...).ConfigureAwait(true)`. That render really finishes on the thread pool; temporary traces showed it completing in well under a second. Its continuation is then posted to the Avalonia dispatcher queue. The test thread was waiting on the command and not pumping the dispatcher, so the queue was never drained. Other tests use an instant fake renderer, whose task has already finished when it is awaited, so nothing is posted. Native stack samples showed every thread idle, with no QuestPDF or Skia frame. It was not established why the mixed partition happens to drain the queue.
- **App impact:** none found. In the app, these commands run on the UI thread, and Avalonia's main loop drains the dispatcher queue. No code on the Morning Message open or copy path blocks on a task: the only `GetAwaiter().GetResult()` calls in Desktop are in `Program.Main` and the background PDF warm-up.
- **Fix:** `tests/…/TestSupport/UiThreadPump.cs`. When the test thread is Avalonia's UI thread, it drains the dispatcher queue (`Dispatcher.UIThread.RunJobs()`) until the command finishes, as the app's loop does, with a 30 s timeout. Otherwise it just awaits. The two tests run Open, Copy Formatted and Copy Picture through it. Their assertions are unchanged, and no product code changed.
- **Validation (macOS, not Windows validation):** both tests now pass when run alone. The clean Release build has 0 warnings and 0 errors. All deterministic partitions pass, with counts identical to the redesign table above: **6,674 passed, 0 failed**, no tests added. Product specification and architecture documentation were reviewed and need no changes.

**First version** (commit `3378235`): 6,660 passed, 0 failed; LOCALTEST `RC16-Phase40-LOCALTEST` (SHA-256 `7f1d2e0054840236d2fecce1f16bc78de969643b72625ef4f272b89346cdb695`); the owner reported it working on the Windows VM. Real-workbook check (counts only, scratch tool outside the repository): the 2026 sheet reads 192 dates with no unmatched columns and 64 dates with breakers.

### Windows checklist (pending — owner)

Use the redesign LOCALTEST package on a Windows computer where Teams is signed in **on that same computer** (the VM strips pasted formatting). Your first-version placements are kept: the file format did not change.

1. **Sidebar:** Placement sits under Passdown. Click it: Week view of this week. Collapse the sidebar: the roster icon shows "Placement" as its tooltip. Go to Calendar and back: still on the same view and week.
2. **Week:** each day header shows its park hours. Empty spots on open days are tinted and the bar counts them. Type names straight into a few cells and tick Closed on one; switch to Passdown and back: everything is saved. Put one name in two locations on the same day and shift: both are outlined and the warning names the day.
3. **Next / previous week and This week:** the badge says Next week / Last week. The Passdown date never changes.
4. **Day:** click a day header. You see the park hours and Avenue / North Gate times, the editor, and the picture with **every** location (closed ones say Closed, empty ones "—"). **Copy Picture** → paste into a Teams chat box (do not send).
5. **Month:** each date shows its hours and All set / N spots to fill / Not started. Click a date: its week opens.
6. **Copy week to next week**, **Copy from previous**, **Edit locations** and **Import from Excel…** still work (import fills only empty dates).
7. **Morning Message** (Passdown → Actions → Morning Message…) with **Include placement picture** on: the picture shows under the preview. **Copy Formatted** → paste into Teams: does the picture appear under DAP/Placement? If Teams drops it, use **Copy Picture** and paste it separately, and tell me which happened.
8. Close the app straight after typing in Week view, reopen: the names are there.
9. Check at 100%, 125% and 150% display scaling, Light and Dark.

## Architecture and specification review

**Product specification:** Updated — §4.1 item 12 (own navigation section), §4.4 (not active until Windows-validated and released; checkpoint named), §22.15 (section, Week default, hours, every location in the picture, picture in Copy Formatted), §24.4 item 3 (picture, not table), §24.6 (section spacing), §24.8 (image exception) and §24A (§24A.2 access, views and dates rewritten for the redesign; §24A.6 picture and Copy Picture; §24A.9 picture restyle deferred).

**Architecture documentation:** Updated — `docs/architecture.md` data-contracts line, `desktop-ui.md` (section ownership, DI singleton, activation/flush, views), `data-and-persistence.md`, `personal-sync.md`, `domain-and-application.md`, `pdf-and-printing.md`, `tools/visual-fixtures/README.md` (`architecture-history.md` is preserved and not edited; this record is the history entry). Dependency direction unchanged (Application ports; Infrastructure and Documents implement/consume and do not reference each other; Desktop composes). Navigation gains `AppSection.Placement` (appended); the shutdown flush now also saves typed placement after the Associate draft. No change to schemas, the placement file format, sync, retrieval, the Passdown PDF pipeline, finalization, updater or packaging.

## Status

First version committed locally as `3378235` (owner request) and reported working on the Windows VM. The redesign is implemented and validated automatically on macOS only and is uncommitted. Windows validation of the redesign, owner acceptance, its commit, merge and release are pending. Nothing merged, pushed, tagged, signed or published.
