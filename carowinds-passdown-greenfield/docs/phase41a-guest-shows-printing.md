# Phase 41A — Guest-friendly daily Shows printing

**Windows status (added 2026-12-11, RC.16 close-out):** the owner used Print Shows on Windows during RC.16 development; no item-by-item checklist results were reported — see §13.

Status: implemented locally and committed; Windows local-test package built; **awaiting owner Windows acceptance**.
Not pushed, merged, tagged or released.

| | |
|---|---|
| Branch | `feature/admissions-placement` |
| Starting commit | `841f0de` (Phase 40D/40E; owner-accepted on Windows per the Phase 41A brief) |
| Implementation commit | `e3913e3` (this record's §9 package details were added in a docs-only follow-up commit) |
| Reviewed source baseline | `841f0de` + this phase's changes (all in the implementation commit) |
| Dirty-tree caveats | `docs/phase38a-github-repository-file-audit.md` was already staged before this phase, is unrelated and was left untouched and uncommitted |
| Authorization | Owner brief "Carowinds Operations — Phase 41A, Guest-Friendly Daily Shows Printing" (2026-12-11), an RC.16 development feature |
| Release status | `v0.1.0-rc.15` is the latest published prerelease; source `<Version>` stays `0.1.0-rc.15`; nothing published, signed, tagged, pushed or merged |
| Database schema / sync formats | Unchanged: SQLite schema 18, sync envelope 1, draft payload 4, finalized snapshot 2; no new file or preference |

## 1. Scope

One new action, **Print Shows**, in Passdown → Shows, that previews, prints or saves a guest-facing show schedule
for the Passdown's open date. Nothing else changes: the Associate Passdown PDF and its three templates, the live
Passdown preview, Create PDF / Print / Save PDF, finalization and History, Admissions Placement, the Morning Message,
retrieval, storage and Personal Sync are untouched.

## 2. Pre-implementation review

- **Shows data.** One authoritative per-date classification already exists: `IShowScheduleService` →
  `ShowScheduleView.Compose` reads the persisted last-known-good `ShowSchedule` record (never the network) into
  `NotChecked / Scheduled / NoShows / NotPublished / ParkClosed / CouldNotCheck / HistoricalNotAvailable`, with
  `LastCheckFailed` and `LastVerifiedAt`. The workspace carries it as `AssociateWorkspace.ShowSchedule`; the Shows page,
  Dashboard and Calendar all read it. Payload: `ScheduledShow(ShowId, Name, Venue?, Times)` — only shows with at least
  one published time; shows listed without times are evidence only.
- **Manual entry / overrides.** There is no manual show entry or override. The Passdown keeps only a *selection*
  (`AssociateShowsSelection`, with saved copies used when the schedule is missing on this computer). The guest printout
  does not use the selection or its saved copies (see decision D2).
- **Status.** No per-performance cancellation status exists in the official data; a show the feed lists without a
  time is not a performance. Nothing in this phase invents one.
- **Time.** The feed publishes Eastern wall-clock start times only; `ShowTimes` orders times past midnight at the end
  of the operating day. Freshness times convert with `EasternTimeZone` (DST-correct).
- **PDF and printing.** QuestPDF generates; PDFium (`IPdfRasterizer`, `IPdfPageImageFactory`) rasterizes offline;
  `IPdfPrintService` (Windows print dialog) and `IPdfSaveFilePicker` (Avalonia save dialog) sit behind platform seams.
  The Passdown preview is debounced and generation-guarded; this feature reuses the seams, not its scheduling.

## 3. Design decisions

| # | Decision | Why |
|---|---|---|
| D1 | A separate document (`Documents/Shows`), not a Passdown template or a page selection of the Passdown | The brief forbids redesigning the Passdown PDF; a guest handout has a different audience. It shares the engine, the embedded Lato faces and the licence setup (`AssociatePassdownPdfGenerator.EnsureInitialized`), and the PDFium preview / print / save seams |
| D2 | The whole verified official schedule for the date, not the Passdown selection | Guests need the full lineup; the selection serves the internal Passdown. Saved selection copies (used only when no schedule is on this computer) are never presented as a confirmed guest schedule |
| D3 | Grouped by show (one row, every time), ordered by first performance then name | The official data is shows-with-times; one row per show lets a guest find a show and all its times on one line, while the order still follows the day. A chronological list repeats names and is longer |
| D4 | Only `Scheduled` prints; every other state explains itself in the dialog and prints nothing | Avoids a misleading empty or unverified schedule. `NoShows` is the only state that says "No shows are scheduled" |
| D5 | Stale verified data (`LastCheckFailed`) prints, with an in-app caution; the paper says when the schedule was checked | It is the last verified schedule for that exact date. The paper carries "as checked <date> at <time> ET … subject to change", never debug wording such as "latest check failed" |
| D6 | Overlay dialog opened from a button beside Select all / Clear | Discoverable where shows are managed; no new page or navigation item. Same overlay pattern as the Morning Message |
| D7 | Generate once on open; Print and Save use exactly the previewed bytes | Preview = output by construction. The schedule cannot change without a refresh, and a date change closes the dialog |
| D8 | Compact retry, then page numbers only on multi-page output via a second render | Mirrors the Passdown's "compress before paginating". QuestPDF's `ShowIf(TotalPages > 1)` footer produced blank duplicate pages (10 physical pages for a 5-page schedule in a scratch render), so it is not used |
| D9 | A titled overload on `IPdfSaveFilePicker` (default interface method) | The save dialog says "Save Show Schedule PDF"; existing implementations and fakes keep working |

## 4. Changes

- `src/Carowinds.Passdown.Documents/Shows/GuestShowScheduleDocument.cs` — `GuestShowRow`,
  `GuestShowScheduleDocumentModel`, `GuestShowScheduleAvailability`, `GuestShowSchedulePlan`,
  `GuestShowScheduleBuilder` (plan from `ShowScheduleView`, messages, cautions, file and print names).
- `src/Carowinds.Passdown.Documents/Shows/GuestShowSchedulePdfGenerator.cs` — `IGuestShowSchedulePdfGenerator`,
  `GuestShowSchedulePdf`, the QuestPDF layout (§5) and page-object counting.
- `src/Carowinds.Passdown.Documents/Associate/AssociatePassdownPdfGenerator.cs` — an empty `internal static
  EnsureInitialized()` that runs the existing static constructor; no other change.
- `src/Carowinds.Passdown.Desktop/ViewModels/GuestShowsPrintViewModel.cs` — the overlay's state and commands.
- `src/Carowinds.Passdown.Desktop/ViewModels/AssociateViewModel.cs` — `GuestShows`, `OpenGuestShowsCommand`,
  `CaptureGuestShowSchedule`, close on date change, optional `guestShowsPdfGenerator` constructor parameter.
- `src/Carowinds.Passdown.Desktop/Views/GuestShowsPrintView.axaml(.cs)` — the overlay (focus handling only in code-behind).
- `src/Carowinds.Passdown.Desktop/Views/AssociateView.axaml` — the Print Shows button; `MainWindow.axaml` — overlay host.
- `src/Carowinds.Passdown.Desktop/Services/IPdfSaveFilePicker.cs`, `AvaloniaPdfSaveFilePicker.cs` — titled save overload.
- Tests: `tests/Carowinds.Passdown.Documents.Tests/Shows/GuestShowScheduleTests.cs` (23),
  `tests/Carowinds.Passdown.Ui.Tests/Phase41AGuestShowsPrintTests.cs` (19).
- `tools/visual-fixtures` — `Phase41AFixtures.cs` (synthetic schedule) and five `P41A-*` scenarios.
- Docs: this record, `AGENT_BUILD_SPEC.md` §4.4, §12.1, §15.6, §22.16, `docs/architecture.md`,
  `docs/architecture/pdf-and-printing.md`, `docs/architecture/desktop-ui.md`.

## 5. The printout

US Letter portrait, 0.75 in margins, black on white (greys only for venue and labels; no colour carries meaning).
Page 1: "Carowinds Show Schedule" (26 pt bold), the full date (16 pt), a 1.5 pt rule. Later pages: "Carowinds Show
Schedule · <date> (continued)". A table with a repeating SHOW / SHOWTIMES label row; each show is one unsplittable
row — name (14 pt bold, wraps), venue beneath (11 pt) when published, and its times (13.5 pt semibold) flowing in a
wider right-hand column, wrapping between times (no-break space inside "1:15 PM"). After the last row, the source
note (9.5 pt italic): "Show times are from the official Carowinds schedule as checked July 2, 2026 at 10:05 AM ET.
Performances and times are subject to change." When the standard layout needs more than one page, a compact profile
(title 22 pt, names 12.5 pt, venues 10 pt, times 12 pt, tighter row padding) is used if it saves a page; multi-page
output carries "Page N of M" bottom right. Twelve shows with venues and 2–4 times each fit one page; a 40-show
stress schedule paginates with every show exactly once and no blank page (tests).

In-app messages for dates with nothing to print: no shows scheduled; park closed; schedule not published yet; not
checked yet (use Check Online); couldn't be checked and nothing verified saved; nothing recorded for a past date.

## 6. Review renders

Generated from synthetic data only, kept in `artifacts/review/phase41a-guest-shows/` (not committed):

- `guest-shows-normal.pdf` / `-page1.png` — four shows, one page (`GUEST_SHOWS_REFERENCE_DIR` with
  `GuestShowScheduleTests.ReferenceRenders_AreWrittenOnlyWhenRequested`).
- `guest-shows-busy.pdf` / `-page1.png`, `-page2.png` — 26 shows with long names and missing venues, two pages.
- `p41a-P41A-ShowsPage-{Light,Dark}-1280x860.png` — the Print Shows button beside Select all / Clear.
- `p41a-P41A-PrintShows-Busy-…`, `-Stale-…`, `-Closed-…` — the overlay with the PDFium preview, the stale-schedule
  caution, and the park-closed message with Print / Save disabled (`tools/visual-fixtures`, one scenario per process,
  1280×860, Light and Dark). Headless Skia renders on macOS are development evidence, not Windows DPI evidence.

## 7. Validation (macOS build host)

| Check | Result |
|---|---|
| Clean Release build (`--no-incremental`, solution) | 0 warnings, 0 errors |
| Deterministic partitions (`build-and-test` skill) | **6,919 passed**, 0 failed: Domain 504, Application 1,604, Infrastructure 1,522, Documents 715 (+23), UI mixed 2,298 (+19), run-alone 35 / 165 / 2 / 7 / 4 / 63. Baseline 6,877 (Phase 40E record) + 42 new |
| Repository guards | 31 passed after this record gained its status lines (the first run failed only `PhaseRecordImpactReviewTests` because they were missing) |
| `tools/visual-fixtures` | builds; five `P41A-*` scenarios render (§6) |
| Existing Passdown PDFs | Unchanged code path: the only edit to `AssociatePassdownPdfGenerator` is an empty static method; all existing Documents tests (692) and the six run-alone classes pass unchanged |
| Windows validation | **NOT EXECUTED** when this record was written — owner checklist §10; owner observation recorded later (§13) |

New tests cover: exact selected date and full date text; names, venues and every time; multiple performances,
duplicate times and duplicate shows; late-night ordering; long names wrapping inside the name column; empty, closed,
not-published, not-checked, could-not-check and past-date-not-recorded states; stale verified data (caution, paper
wording); past-date caution; Eastern time across DST; no ids or internal data on the paper; US Letter one page;
40-show pagination with headings on every page, every show exactly once and no blank page; twelve shows on one page;
deterministic output; empty model refused; preview = print = save bytes; print/save names and dialog title; print
cancel/failure messages; no draft save, no online check; whole schedule regardless of selection; date switching
closes and reopening uses the new date; an in-flight generation discarded on date change; preview images released on
close; no rasterizer → Print/Save still work; multi-page preview and print page count; command disabled until a date
loads; markup (button placement, overlay host, accessible names, Escape).

## 8. Documentation maintenance

**Product specification:** Updated

`AGENT_BUILD_SPEC.md` §4.4 (approved, not yet released), new §12.1 (Guest Shows printing), §15.6 (separate guest
document) and new §22.16 (acceptance criteria). Authority: owner brief "Phase 41A — Guest-Friendly Daily Shows
Printing" (2026-12-11).

**Architecture documentation:** Updated

`docs/architecture.md` (Phase 41A paragraph), `docs/architecture/pdf-and-printing.md` (the `Documents/Shows`
document, pagination and the `ShowIf` finding), `docs/architecture/desktop-ui.md` (`GuestShowsPrintViewModel`,
overlay, titled save overload). No project reference, package, DI registration, persistence, schema, sync,
retrieval, threading-model or packaging change.

Compatibility and performance: no stored data changes, so earlier builds open everything. Nothing runs until Print
Shows is clicked; generation and rasterization (≈ 6 MB per previewed page at 1.75 px/pt) happen once per open, off
the UI thread, and are released on close.

## 9. Windows local-test package

| Item | Value |
|---|---|
| Label | `RC16-Phase41A-LOCALTEST` (new folder; Phase 40E1 and every other earlier package untouched) |
| Built from | `e3913e3` (clean tree apart from the unrelated staged `docs/phase38a-github-repository-file-audit.md`) |
| Version shown in the app | `0.1.0-rc.16-LOCALTEST.phase41a` |
| ZIP | `artifacts/local-test/RC16-Phase41A-LOCALTEST/LOCAL-ONLY-RC16-Phase41A-LOCALTEST-win-x64.zip` |
| SHA-256 | `64224d858a95d6237bd3b0e23258883bba4fadc2ae8c806b0c8cdcfb961282de` |
| Size | 77,383,054 bytes (73.8 MB), 308 files |
| Command | `pwsh` 7.6.10: `Build-PortableRelease.ps1 -LocalTestLabel RC16-Phase41A-LOCALTEST -LocalTestVersion 0.1.0-rc.16-LOCALTEST.phase41a` |

Checks after the build:

- Release-content validation passed for the folder and the ZIP (script output).
- `CAROWINDS_RELEASE_ZIP=<zip>` with the `RealReleaseZip` and `RepositoryGuards` filters: 32 passed, 0 failed.
- The ZIP contains no database, WAL/SHM, draft, sync, key or signature files.
- A SHA-256 listing of every file under `artifacts/releases` and `artifacts/local-test`, excluding the new folder, is identical before and after the build (6,291 files), so RC.15 assets and Phase 40E1 are unchanged.
- This is an unsigned local-only test package, not a release; nothing was signed, tagged, pushed or published.

## 10. Windows checklist (pending — owner)

Use test data you are comfortable printing. Report each item as pass, or what you saw.

1. **Normal schedule:** Passdown → a date with shows → Shows → **Print Shows**. The dialog shows the full date and a
   white page preview: "Carowinds Show Schedule", the date, each show with its location (when Carowinds lists one)
   and every time. Compare against the Shows page: same shows, same times; none missing, none invented.
2. **Whole schedule:** uncheck some shows on the Shows page and open Print Shows again: the printout still lists
   every show for the date (the selection only affects the Passdown).
3. **Busy schedule:** a date with many shows: if it needs two pages, page 2 starts "(continued)", the SHOW /
   SHOWTIMES labels repeat, no row is cut in half, "Page 1 of 2" appears, and there is no blank last page.
4. **Empty and closed dates:** a closed date, a date with no shows, a date far in the future (not published / not
   checked) and a past date with nothing recorded: each shows a plain reason, and Print / Save PDF are disabled.
5. **Preview readability:** text in the preview is sharp; the page scrolls; long show and venue names wrap rather
   than being cut off.
6. **Save PDF:** Save PDF… → the dialog says "Save Show Schedule PDF" and suggests
   `Carowinds-Show-Schedule-YYYY-MM-DD.pdf` for the open date; open the saved file — it matches the preview.
7. **Microsoft Print to PDF:** Print… → choose Microsoft Print to PDF → save → the file matches the preview; the
   app says "Sent to Microsoft Print to PDF."
8. **Physical printer (if available):** print one page; black-and-white output is clear and readable at arm's length.
9. **Themes:** Light and Dark app themes — the dialog follows the theme, the page preview stays white.
10. **Display scaling:** 125%, 150% and 200% — the dialog fits, buttons are reachable, preview text stays sharp.
11. **Keyboard:** opening puts focus on Close; Tab reaches Save PDF… and Print…; Escape closes and focus returns to
    Print Shows.
12. **Date switching:** close the dialog, change the Passdown date, reopen Print Shows — the dialog shows the new
    date and its schedule, never the previous one.
13. **No modification of operational data:** after printing and saving, the Passdown shows "Not saved yet" / the
    same save state as before, History is unchanged, and the full Passdown Create PDF / Print / Save PDF output is
    the same as before this build.
14. **Offline:** disconnect the network and open Print Shows for a date checked earlier: it still works from the
    saved schedule; nothing tries to go online.

## 11. Known limitations

- Not tested on Windows; the Windows print dialog, physical printing and display scaling need the VM.
- The official feed has no per-performance cancellation status, so a cancelled performance can appear until the
  official schedule changes and is checked again (the paper says performances are subject to change).
- The overlay shows a stale-schedule caution but still allows printing the last verified schedule (decision D5).
- Two short follow-ups were noticed but are out of scope: the existing Morning Message dialog uses a `copyError`
  style defined only inside `AssociateView`, so its error text is not red in the shell overlay; and the
  Passdown footer's page indicator also uses `ShowIf(TotalPages > 1)` — not investigated here for the blank-page
  behaviour observed with this document's layout (existing Passdown pagination tests pass).

## 12. Follow-up investigation: "Season passes and shows are not showing up in the preview"

Owner report while testing `RC16-Phase41A-LOCALTEST` on Windows (2026-12-11). Investigated both the full Passdown
preview and the Print Shows preview with synthetic data; no production code was changed.

**Result: not reproduced as a code defect.** Phase 41A does not touch the full Passdown pipeline, and the
established inclusion rules explain every case where either section is absent.

Evidence:

- **Diff review (`841f0de..646c032`).** Every source change is additive. In the full Passdown path the only edits
  are an empty `AssociatePassdownPdfGenerator.EnsureInitialized()` and a titled save-dialog overload whose
  two-argument form still says "Save Passdown PDF". The model builder, templates, `WithDraftApplied`,
  `BuildDraft`, section selection, Shows composition (`AssociateWorkspace.Shows`) and product composition are
  unchanged. Print Shows reads `Workspace.ShowSchedule` only and writes nothing. The shared preview scheduler
  is stateless (`Task.Run`), and the PDFium rasterizer serializes on `PdfiumNative.Sync`.
- **Reproduction.** `Phase41AFullPassdownSectionsRegressionTests` (17 tests) drives the real `AssociateViewModel`
  live preview through the real QuestPDF generators with a synthetic Gold Season Pass ($99) and synthetic
  official show schedules.
  - With Season Passes on, Shows on and the date's show selected, both print in Classic, Modern and Compact.
  - Each switch controls its own section independently.
  - Switching dates prints only the new date's shows.
  - Print Shows prints the whole confirmed schedule, never a Season Pass, and hands Print and Save the same
    bytes. The full Passdown preview bytes, its switches and the draft are unchanged (no save calls).
  - Closed, not-published, not-checked and could-not-check schedules print no shows anywhere, while Season
    Passes still print.
- **Baseline comparison.** The 12 full-Passdown tests from that class, run unchanged on a temporary detached
  worktree at `841f0de` (Phase 40D/E, the Windows-accepted 40E1 source), pass there too: identical behaviour
  before and after Phase 41A. The worktree was removed afterwards.

Conditions that leave a section out (all pre-existing, unchanged by 41A):

| Preview | Section absent when |
|---|---|
| Full Passdown — Season Passes | The **Season Passes** Include in Passdown switch is off. This is the built-in default for a date with no saved draft unless Settings → Passdown Preferences turns it on (Phase 31D). The pass's own include box can also be unchecked. Absent too when the pass has no official price (unavailable option), is archived or expired in the catalog, or is a renewal or membership row (only new-purchase Season Pass prices print, Phase 25). |
| Full Passdown — Shows | The **Shows** switch is off (built-in default), or no show is ticked (shows are never pre-selected, Phase 21C). Also absent when the date's official show schedule has not been checked online on this computer (selecting a date never retrieves), or says closed or not published, or a selected show is no longer listed. |
| Print Shows | Only a confirmed (Scheduled) official schedule prints; any other state shows a message instead (decision D4). Season Passes never appear by design (spec §12.1). |

Validation after adding the tests: clean `--no-incremental` Release build, 0 warnings and 0 errors.
Deterministic partitions: **6,936** passed, 0 failed (Domain 504, Application 1,604, Infrastructure 1,522
including repository guards, Documents 715, Ui mixed 2,315; run-alone 35/165/2/7/4/63). The memory guard killed
nothing.

Maintenance review for this follow-up: the product specification was reviewed and needs no change (the observed
behaviour matches §12, §12.1 and the Phase 21C/25/31D rules); the architecture documentation was reviewed and
needs no change (tests and this record only). The phase's status lines in §8 are unchanged.

If the owner still sees a missing section with both switches on and a show ticked, the date, the template, which
preview, and a screenshot of the Season Passes rows and the Shows list are needed to investigate further.

### 12.1 Owner re-verification package

| Item | Value |
|---|---|
| Label | `RC16-Phase41A2-LOCALTEST` (new folder; `RC16-Phase41A-LOCALTEST`, Phase 40E1 and every earlier package untouched) |
| Built from | `fe6b428` (app source identical to `e3913e3`; this build adds only tests and this record, so app behaviour matches Phase 41A) |
| Version shown in the app | `0.1.0-rc.16-LOCALTEST.phase41a2` |
| ZIP | `artifacts/local-test/RC16-Phase41A2-LOCALTEST/LOCAL-ONLY-RC16-Phase41A2-LOCALTEST-win-x64.zip` |
| SHA-256 | `03ea54d07154d7dd5d9484f101a2374ebe3cab966805d86365a9b3276c355099` |
| Size | 77,383,729 bytes (73.8 MB), 308 files |

Checks after the build: the script's release validation passed for the folder and the ZIP. The `RealReleaseZip`
check and the repository guards: 32 passed, 0 failed. The ZIP has no database, WAL/SHM, draft, sync or key files.
The sorted SHA-256 listing of all 6,857 files under `artifacts/releases` and `artifacts/local-test`, excluding the
new folder, is identical before and after the build. The package is unsigned and local-only.

Windows re-check (owner):

1. Settings → Passdown Preferences: note whether **Season Passes** and **Shows** start checked. The built-in
   default is off for both.
2. Open the Passdown for a date with a show schedule, then **Check Online** for that date (selecting a date never
   retrieves). The Shows page should list shows with times.
3. Products: turn **Season Passes** on under Include in Passdown and make sure the Season Pass rows are ticked.
   Expected: Season Passes appear in the live preview.
4. Shows: turn **Include in Passdown** on and tick one or more shows (or **Select all**). Expected: those shows
   appear in the live preview.
5. Switch the template to Classic, Modern and Compact. Expected: both sections appear in each.
6. Turn either section off. Expected: only that section disappears.
7. Open **Print Shows**. Expected: the date's whole show schedule, with no Season Passes. Print and Save PDF give
   the same document.
8. Close Print Shows. Expected: the live preview, both switches and the save status are unchanged.
9. If a section is still missing after steps 3–4, send the date, template, which preview, and a screenshot of the
   Season Passes rows and the Shows list.

## 13. Owner Windows observation (added 2026-12-11, RC.16 close-out)

What was observed: the owner tested the Print Shows workflow on Windows during RC.16 development
(`RC16-Phase41A-LOCALTEST`; the §12 preview report came from that testing) and later reported "everything works" for
`RC16-Phase42A1-LOCALTEST` (Phase 42A §16), which contains Print Shows unchanged apart from Phase 42A's print summary
wording. What was not reported: the §10 checklist and the §12 re-check steps were not reported item by item, so none of
them is recorded as individually passed; printer-driver, paper-size and printing-benchmark results on Windows are not
evidenced. Print Shows is treated as functionally observed on Windows, not as fully checklist-accepted. Recorded in the RC.16 development close-out (`docs/rc16-development-closeout.md`).
