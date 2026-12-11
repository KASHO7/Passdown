# Phase 40 — Admissions Placement

## Decision and baseline

| Item | Value |
| --- | --- |
| Approval | Product owner, 2026-12-10, in conversation: approved the Admissions Placement plan, with these conditions: keep the history to refer back to (no expiry, replacing the proposed 90 days); create a checkpoint so the feature can be reverted; match the current UI/UX; the picture should keep the Excel sheet's ethos but be better. |
| Branch | `feature/admissions-placement`, created from `df60b38` |
| Revert point | Local branch `checkpoint/pre-admissions-placement` at `df60b38` (Phase 39 commit). Reverting the feature means returning to this branch; the placement file `admissions-placement.json` is then simply never read. |
| Source baseline | `df60b38` (Phase 39: Morning Message for team leads) |
| Dirty-tree caveat | `docs/phase38a-github-repository-file-audit.md` was already staged (unrelated Phase 38A work) and is not part of this phase |
| Version | `0.1.0-rc.15` unchanged (nothing bumped, tagged, pushed or published) |
| Schemas | SQLite 18, Draft 4, Snapshot 2, Sync 1 — all unchanged; no migration |

## Scope implemented

Spec: `AGENT_BUILD_SPEC.md` §4.1 item 12, §4.4, §22.15, §24.4, §24.6, §24.8 and new §24A.

- Associate → Actions → **Placement…** opens an overlay with its own date bar (‹ date › Today, a Today / Tomorrow / Yesterday / Planned ahead / Past date badge and the cached park hours). Any date, including future dates, can be edited; the Passdown date, draft and autosave never change and nothing is fetched online.
- Grid: each location with Open, Close and Closed; Breaker / Float AM 1, AM 2, PM 1, PM 2. Name suggestions come from names already used. A name placed twice on the same shift is outlined and listed in a warning (names split on "/").
- **Copy from previous** (most recent earlier date with a placement) and **Copy week to next week** (Monday–Sunday; fills only empty dates and says how many were kept).
- **Copy Image**: a PNG picture for Teams — the workbook's location colours as a stripe and light tint, the app's navy title bar with date and park hours, closed and empty locations left out. A live preview sits beside the grid.
- **Edit locations** inside the overlay (rename, reorder, hide, add). A hidden location still shows on a date that has names for it. This is a small change from the plan, which said Settings: keeping it beside the grid needs no new Settings section.
- **Import from Excel…**: choose the workbook, pick a year sheet (newest by default), see dates found, how many already have a placement and unmatched columns, then confirm. Import fills only empty dates.
- Morning Message: **Include placement table** (default on) adds the open date's placement to the DAP/Placement section (HTML table in Copy Formatted, plain lines in Copy Plain Text). Formatted copy now puts a blank paragraph between sections (owner request: no space between subsections when pasted).

Out of scope (spec §24A.9): sync, sharing, scheduling rules, auto-assignment, editing past years' sheets, writing back to Excel.

## Implementation

| Layer | Files |
| --- | --- |
| Application | `Placement/PlacementModels.cs` (models, defaults, `IPlacementStore`), `Placement/PlacementImport.cs` (`IPlacementWorkbookReader`, `PlacementLocationMatcher`), `Placement/IImageClipboardWriter.cs`; `MorningMessage/MorningMessageContent.cs` (`IncludePlacement`) |
| Infrastructure | `Placement/FilePlacementStore.cs`, `Placement/XlsxPlacementWorkbookReader.cs`; `Clipboard/WindowsFormattedClipboardWriter.cs` (image write, `DibPayload`); `Preferences/FileMorningMessageStore.cs` |
| Documents | `Placement/PlacementTable.cs`, `Placement/PlacementImageRenderer.cs`; `MorningMessage/MorningMessageDocument.cs`, `MorningMessageBuilder.cs`, `MorningMessageRenderers.cs` |
| Desktop | `ViewModels/PlacementViewModel.cs`, `ViewModels/PlacementRowViewModels.cs`, `Views/PlacementView.axaml(.cs)`, `Services/PlacementServices.cs`, `Converters/PngBytesToBitmapConverter.cs`; `AssociateViewModel`, `MorningMessageViewModel`, `AssociateView.axaml`, `MorningMessageView.axaml`, `MainWindow.axaml`, `App.axaml.cs` |
| Tests | `Documents.Tests/Placement/PlacementTableTests.cs`, `Infrastructure.Tests/Placement/PlacementInfrastructureTests.cs`, `Ui.Tests/PlacementViewModelTests.cs`; Morning Message builder and store tests extended; `Phase35DShowsNotesPolishTests` and `Phase35BPassdownWorkspaceTests` updated for the new Actions entry (13 items) |
| Tools | `tools/visual-fixtures/Phase40Fixtures.cs` and `P40-*` scenarios (synthetic names) |

Privacy: placement names are never logged (only exception types), fixtures and tests use synthetic names only, the store is local and outside the sync folder, and typed text is HTML-encoded in the formatted copy. The real workbook was read during development only by a scratch tool that printed counts; no names were recorded.

## Validation

### Automated (macOS, not Windows validation)

Clean Release build (`--no-incremental`): 0 warnings, 0 errors. Deterministic partitions (`Category!=LiveSmoke`), 2026-12-10:

| Partition | Passed |
| --- | --- |
| Domain | 504 |
| Application | 1,531 |
| Infrastructure | 1,500 |
| Documents | 669 |
| UI mixed | 2,183 |
| OperationsCalendarViewTests | 35 |
| Phase15ERealWindowLayoutTests | 162 |
| RealWindowStartupTimingTests | 2 |
| SpellCheckNavigationLifecycleTests | 7 |
| Phase21DMathEditorWindowTests | 4 |
| Phase33PreviewWindowTests | 63 |
| **Total** | **6,660**, 0 failed (baseline 6,610 after Phase 39; +50 new) |

The first full run found four failures caused by this change and fixed in it: the two Actions-menu order/count tests (new
Placement… entry) and two missing-file references until this record existed.

LOCALTEST package (local only, not a release): `artifacts/local-test/RC16-Phase40-LOCALTEST/LOCAL-ONLY-RC16-Phase40-LOCALTEST-win-x64.zip`,
displayed version `0.1.0-rc.16-LOCALTEST.phase40`, SHA-256 `7f1d2e0054840236d2fecce1f16bc78de969643b72625ef4f272b89346cdb695`,
308 files, release-content validation passed.

Real-workbook check (counts only, scratch tool outside the repository): the 2026 sheet reads 192 dates with no unmatched
columns and 64 dates with breakers. Older sheets have extra columns that do not match (out of scope).

Visual check (headless Skia, 1280×860, Light and Dark; not Windows DPI evidence): `P40-Placement-Typical`,
`-Duplicate`, `-Locations`, `-Empty`, `P40-Actions`, `P40-MorningMessage`. The Edit locations name fields were given one
fixed width after the first render.

### Windows checklist (pending — owner)

Use the LOCALTEST package on a Windows computer where Teams is signed in **on that same computer**.

1. Associate → Actions → **Placement…** opens on the Passdown date. Move to tomorrow and next week: the Passdown date does not change; the badge says Tomorrow / Planned ahead; park hours show when the calendar has them.
2. Type names, tick Closed on one location, add Breaker / Float names. Close and reopen: everything is still there. Place one name twice on the same shift: both boxes are outlined and the warning names it.
3. **Import from Excel…** → choose `Admissions Daily Placement 1.xlsx` → sheet 2026 → check the counts → Import. Spot-check two dates against Excel. Re-import: nothing is overwritten.
4. **Copy Image** → paste into a Teams chat box (do not send): the picture appears, readable, closed and empty locations left out.
5. **Copy week to next week** from a week with placements: next week's empty dates fill; dates you already planned stay.
6. Morning Message with **Include placement table** on → **Copy Formatted** → paste into Teams: the placement shows as a table (if Teams flattens it, report it — the fallback is plain lines), and there is a blank line between sections (Operations, DAP/Placement, prices, Break Plan, Reminders, OD Notes).
7. Edit locations: rename one, hide one, move one: the grid and picture follow; a past date with names for the hidden location still shows it.
8. Check at 100%, 125% and 150% display scaling, Light and Dark.

## Architecture and specification review

**Product specification:** Updated — §4.1 item 12, §4.4 (not active until Windows-validated and released; checkpoint named), §22.15, §24.4 item 3, §24.6 (section spacing), §24.8 and new §24A.

**Architecture documentation:** Updated — `docs/architecture.md` data-contracts line, `desktop-ui.md`, `data-and-persistence.md`, `personal-sync.md`, `domain-and-application.md`, `pdf-and-printing.md`, `tools/visual-fixtures/README.md` (`architecture-history.md` is preserved and not edited; this record is the history entry). Dependency direction unchanged (Application ports; Infrastructure and Documents implement/consume and do not reference each other; Desktop composes). No change to schemas, sync, retrieval, the Passdown PDF pipeline, finalization, startup, updater or packaging.

## Status

Implementation and automated validation on macOS only. Windows validation, owner acceptance, commit, merge and release
are pending. Nothing committed, merged, pushed, tagged, signed or published.
