# Phase 40E — Admissions Placement adaptive picture redesign

**Windows acceptance (added 2026-12-11, RC.16 close-out):** the owner confirmed that Admissions Placement works on Windows — overall acceptance; see §10.

Status: implemented locally; owner approved the look from real renders (2026-12-11) with one change — the title is the
date, not "Today's / Tomorrow's / weekday's Placement" (§3a); local test build prepared; awaiting Windows validation.
Not committed, not released.

| | |
|---|---|
| Branch | `feature/admissions-placement` |
| Starting commit | `7f36f54` (Phase 40C) plus the uncommitted Phase 40D + polish tree (`RC16-Phase40D1-LOCALTEST` source) |
| Ending commits | none (uncommitted) |
| Reviewed source baseline | `7f36f54` + working tree as of this record (dirty; see caveats) |
| Dirty-tree caveats | Phase 40D, its polish and this phase are all uncommitted; `docs/phase38a-github-repository-file-audit.md` is staged, unrelated and untouched |
| Authorization | Owner request "Admissions Placement — Adaptive Picture Redesign" (2026-12-11) with mock-up; owner reply "Approve the look" (2026-12-11) after reviewing renders A–G; owner follow-up (2026-12-11): show the date instead of "Sunday's / Tomorrow's / Today's" |
| Release status | RC.15 is the latest published prerelease; nothing published, signed, tagged, pushed or merged |
| Database schema / sync formats | Unchanged: SQLite schema 18, sync envelope 1; placement, rules, roster and display files unchanged |

## 1. Scope

Only the exported placement picture, its preview and the Teams copy paths that consume it (Copy Picture, the
Morning Message picture). The Placement editor, Week / Day / Overview, roster, Admissions One rule, operating rules,
seasonal closures, Excel import, storage, Personal Sync and other workspaces are unchanged apart from the small
"typed Closed is a status" fix in §3.

## 2. Pre-implementation review

- **Pathways.** One builder (`PlacementTableBuilder.Build`) and one renderer (`PlacementImageRenderer.RenderPng`) were
  already shared by the Day preview (`PlacementViewModel`, debounced, off the UI thread, only while shown), Copy
  Picture (`AvaloniaPlacementImageCopier`) and the Morning Message (`AssociateViewModel.LoadPlacementTableAsync` →
  embedded PNG). No new pathway was needed; the renderer was rewritten in place.
- **Closures.** The model already distinguishes an intentional closure from an automatic one:
  `PlacementAssignment.IsClosed` is the date's own Closed choice (⋯ → Closed for this date; the Excel import's
  "Closed" cells), while rules, range exceptions and the park are evaluated as `PlacementLocationState` with
  `PlacementStatusSource`. No data or schema change was required.
- **The word "Closed".** `PlacementEligibility.Names`, the duplicate check and the known-names list already ignored
  it, so it never reached Admissions One checks, duplicate warnings or suggestions, and the roster is never filled
  automatically. Two places still counted it as a person: the Day row's conflict / Assigned category and the
  Overview "assigned" count. Fixed (§3).
- **Checkpoint.** `artifacts/checkpoints/pre-placement-picture-v2/` (`tracked.patch`, `untracked.tgz`, `BASE`,
  README) captures the Phase 40D + polish tree before this work. Baseline: the 6,859-test run of the polish, with no
  code change in between.

## 3. Changes

- `Documents/Placement/PlacementTable.cs` — `Rows` is one list: locations with names plus locations with the date's
  Closed choice (`IsClosedForDate`, Closed | Closed); automatic closures and empty locations left out; the
  `ClosedLocations` list, `BreakersText`, `ColumnCount` and the fixed title removed. `Kicker`, `Title`
  (the full date, §3a), `CompactHoursLine`, `HasHours`, `BreakerNames`,
  `OpenLines` / `CloseLines`, `IsClosedWord`; `IsEmpty` ignores closures.
- `Documents/Placement/PlacementImageRenderer.cs` — rewritten: `PlacementPictureDensity`, `PlacementPictureLayout`,
  `DensityFor`, `LayoutFor` (Lato-measured columns, eased sizes, location column capped at 300 pt, page 760–960 pt),
  `RenderPng` (warm palette from the brief: #FFFDF8 page, #253C43 text, #626C6D / #687568 secondary, #E2E1D9
  separators, #D39832 / #769A89 accents, #E9EDDF / #344B3C Breaker, #536E58 Opening, #536775 Closing headings),
  `Measure`.
- Desktop: `PlacementRowViewModel.HasPeople` drives conflict, category and a "Closed (typed in the field)" status;
  `PlacementOverviewViewModel` counts people via `PlacementEligibility.Names`.
- Tests: `PlacementTableTests` rewritten (content rules, breakers, header, density, layout, measurement, rendering,
  examples A–G as `PictureExamples`); `PlacementViewModelTests` copy test updated for the single list and a new
  typed-Closed Day-row test; `Phase40DPlacementPolishTests` adds a typed-Closed Week / Admissions One test.

### 3a. Title follow-up (owner, 2026-12-11)

After approving the renders the owner asked for the date instead of "Sunday's / Tomorrow's / Today's". The title is
now the full date ("Saturday, December 12, 2026") under "Carowinds · Admissions Placement"; the separate date line
and the `today` parameter that chose the wording (in `PlacementTableBuilder.Build`, `PlacementDayEditor` and
`AssociateViewModel.LoadPlacementTableAsync`) are removed, so those calls are as they were before this phase. The
review renders in `artifacts/review/phase40e-picture/` were regenerated. Package: `RC16-Phase40E1-LOCALTEST` (§7).

**Rendering decisions.** Names one line per person, centred; long names wrap at spaces or hyphens and the row grows —
never truncated or shrunk below 15 pt. Number below the name up to seven rows, inline from eight. A typed "Closed"
and Closed rows use regular grey text, no colour or icon. An empty field shows a faint dash. Breaker names flow in
one tinted strip after the heading and wrap when needed. Logical width 760–960 pt rendered at 192 dpi
(≈2,000–2,600 px). A quiet four-location day measures about 3:2 rather than 16:9; reaching 16:9 would need empty
space, which the brief rules out. The Morning Message keeps embedding the PNG at 760 px.

**Performance.** No trigger changed: the Day preview still renders only while shown, after its 250 ms debounce,
off the UI thread behind its generation counter; Copy Picture and the Morning Message render the current day on
demand (never a cached image). Layout reads the embedded fonts once (lazy) and does no disk, database or network
access. Week / Overview never render.

## 4. Review renders

Real renders from `PlacementImageRenderer` with synthetic names (`PLACEMENT_REFERENCE_DIR` with
`PlacementTableTests.ReviewExamples_AllRender`), kept in `artifacts/review/phase40e-picture/` (not committed): A quiet
day, B intentional closure, C seven locations, D eleven, E fifteen with custom locations, F long and multiple names,
G1–G8 edge cases (one / two locations, open- or close-only, four breakers with closures and typed Closed, unknown
hours, buyout with early gates, park closed with a breaker only, no assignments → no picture). Approved by the owner.

## 5. Validation

| Check | Result |
|---|---|
| Deterministic partitions (`build-and-test` skill) | After the title follow-up: 6,877 passed (all partitions, guards included). First run, before it: 6,877 passed: Domain 504, Application 1,604, Infrastructure 1,522, Documents 692, UI mixed 2,279, run-alone classes 35 / 165 / 2 / 7 / 4 / 63. The first Infrastructure run failed two link guards only because this record did not exist yet; rerun after writing it: 31 / 31 |
| Clean Release build | `--no-incremental`: 0 warnings, 0 errors; `tools/visual-fixtures` and `tools/perf-benchmarks` build |
| Repository guards | 31 passed |
| Local test package | `RC16-Phase40E1-LOCALTEST` (title follow-up) built the same way and checked the same way — release validation (308 files), `RealReleaseZip` + guards 32 / 32, releases and all earlier local-test ZIPs (40E included) byte-identical. Before it, `RC16-Phase40E-LOCALTEST` built; release validation passed (308 files); `RealReleaseZip` passed; 42 `artifacts/releases` files byte-identical before and after; earlier 40D / 40D1 ZIPs unchanged; no placement, roster, rules, preference, database or sync files in the ZIP |
| Windows validation | NOT EXECUTED when this record was written; overall owner acceptance recorded later (§10) |

## 6. Documentation maintenance

**Product specification:** Updated

`AGENT_BUILD_SPEC.md` §24A.6 describes the Phase 40E picture and marks the Phase 40C board superseded; the
placement note in §22.15 is updated to match.

**Architecture documentation:** Updated

`docs/architecture/pdf-and-printing.md` (placement picture), `docs/architecture/desktop-ui.md`
(`HasPeople`) and the `docs/architecture.md` baseline paragraph. No dependency, DI, persistence, sync,
threading or packaging change.

## 7. Windows checklist (pending — owner)

Package: `artifacts/local-test/RC16-Phase40E1-LOCALTEST/LOCAL-ONLY-RC16-Phase40E1-LOCALTEST-win-x64.zip`
(73.7 MB, 308 files, SHA-256 `ce2b9859094c3765c6467873bb5b3dcd71c8613d8d1f9e114cc11d5d6ee22cb0`). Extract to a new folder and run `Carowinds.Passdown.Desktop.exe`; Settings → About shows
`0.1.0-rc.16-LOCALTEST.phase40e1`. It replaces the first 40E build (`RC16-Phase40E-LOCALTEST`, SHA-256
`96036480e0e832710cd457580fce7535fbb31effe6a4c1d1638ed191f64d6603`, kept unchanged; its title still said "Today's
Placement") and the 40D1 test build (everything from §13 and §15 of the Phase 40D record is included). No file format changed, so
your placements, rules, roster and settings are kept.

1. **Look:** Placement → Day on a date with names → show the preview. Warm off-white picture, gold and green
   accents, "Carowinds · Admissions Placement" over the full date as the title (never "Today's" or "Tomorrow's"),
   park hours on the right.
2. **One list:** Location | Opening | Closing once; each location with names in list order with its colour bar.
   Empty locations are not shown. There is no separate Closed section.
3. **Intentional closure:** ⋯ → Closed for this date on an empty location: it appears in the list as Closed |
   Closed. A location closed by its season or rule and left alone does not appear.
4. **Typed Closed:** type "Closed" in one field (also in Admissions One): no red outline, the other field is
   unchanged, the picture shows Closed in that column only, and "Closed" is never offered as a suggestion.
5. **Breaker:** fill two or more Breaker / Float fields (one with "Name / Name"): the picture shows one "Breaker"
   strip with every name and no AM / PM labels; clear them all: the strip disappears.
6. **Busy day:** a date with ten or more locations filled: smaller but readable names, location numbers beside the
   names, a taller picture; a long name wraps onto a second line rather than being cut off.
7. **Copy Picture → Teams:** paste into a Teams chat on the same PC; it is crisp and readable at normal zoom.
8. **Morning Message:** Passdown → Actions → Morning Message… with Include placement on: the same new picture
   beside the preview and in Copy Formatted when pasted into Teams; Copy Picture works too.
9. **Hours line:** a buyout or changed Avenue / North Gate date shows its small extra line; a date without
   published hours says so (no invented times).
10. **Speed:** typing in Day with the preview shown stays smooth (the picture updates after a short pause);
    Week and Overview are as fast as in 40D1.
11. Check at 100%, 125% and 150% display scaling, in both Light and Dark app themes: the picture itself stays light.

Report each item as pass, or what you saw.

## 8. Rollback

- **Use the previous build:** run `RC16-Phase40D1-LOCALTEST` again; no data changed format, so everything opens there.
- **Restore the source to before this phase:** `artifacts/checkpoints/pre-placement-picture-v2/` — from the project
  folder, `git checkout 7f36f54 -- .`, `git apply tracked.patch`, `tar -xzf untracked.tgz` (see its README). Further
  back: `checkpoint/pre-placement-roster` (Phase 40C).

## 9. Known limitations

- Not tested on Windows; headless renders on macOS are not Windows evidence (fonts are embedded, so layout should
  match, but Teams paste and display scaling need the VM).
- The quiet-day picture is about 3:2, not 16:9 (see §3).

## 10. Owner Windows acceptance (added 2026-12-11, RC.16 close-out)

The owner confirmed that Admissions Placement works on Windows. This is recorded as **overall owner acceptance**, which
covers the adaptive placement picture of this phase. The §7 checklist was not reported item by item, so no individual
step (including Teams paste or display-scaling checks) is recorded as passed. The latest package for this phase is
`RC16-Phase40E1-LOCALTEST` (SHA-256 `ce2b9859094c3765c6467873bb5b3dcd71c8613d8d1f9e114cc11d5d6ee22cb0`, re-verified on
disk); every later LOCALTEST of this branch also contains it. Recorded in the RC.16 development close-out (`docs/rc16-development-closeout.md`).
