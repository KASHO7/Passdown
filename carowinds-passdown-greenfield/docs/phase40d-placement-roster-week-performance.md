# Phase 40D — Admissions Roster, side-by-side Week grid and Placement performance

**Windows acceptance (added 2026-12-11, RC.16 close-out):** the owner confirmed that Admissions Placement works on Windows — overall acceptance; see §16.

Status: **Owner approved R1–R10 as recommended on 2026-12-11 ("Approve all"). Milestones A–G implemented locally
(2026-12-11); the owner accepted the B, C, D and E visual checkpoints and authorized F and G. Uncommitted on
`feature/admissions-placement` (on `7f36f54`). LOCALTEST `RC16-Phase40D-LOCALTEST` built; Windows checklist (§13)
pending; post-implementation polish (§15) done locally, LOCALTEST `RC16-Phase40D1-LOCALTEST` (supersedes the 40D
package for testing).** Not committed, pushed, merged, tagged or released. §1–§6 below are the original audit and plan.

## 1. Repository state (2026-12-11)

| Item | State |
| --- | --- |
| Branch | `feature/admissions-placement` (local only; not pushed) |
| HEAD | `7f36f54` Phase 40C (committed at the owner's request) on `63290e4` (Phase 40 redesign) |
| Staged, unrelated | `docs/phase38a-github-repository-file-audit.md` — left untouched |
| Uncommitted | none apart from this record and the benchmark |
| Rollback checkpoint | **new** local branch `checkpoint/pre-placement-roster` = `7f36f54`; earlier: `checkpoint/pre-placement-refinement` = `63290e4`, `checkpoint/pre-admissions-placement` = `df60b38` |
| Fix branch | `claude/affectionate-visvesvaraya-06c3da` (`c73c8b5`, test-hang fix, already applied in `7f36f54`) |
| Version | `Directory.Build.props` `0.1.0-rc.15` (unchanged); last local test build `RC16-Phase40C-LOCALTEST` |

Baseline tests (macOS, Release, `Category!=LiveSmoke`, same source as `7f36f54`): **6,760 passed, 0 failed**
(Domain 504, Application 1,564, Infrastructure 1,514, Documents 676, UI mixed 2,229, run-alone classes 35 / 162 /
2 / 7 / 4 / 63); clean build 0 warnings, 0 errors. Not Windows validation.

## 2. What exists now (read from source, not from older records)

- **Placement section** (`PlacementViewModel`, ~1,650 lines; `PlacementDayEditor`; `PlacementRowViewModels`;
  `PlacementOverviewViewModel`; `PlacementView.axaml` + code-behind for Week scroll sync). Day default; Week; Overview.
- **Names** are free text per field. Several people in one field are written `A/B` or `A, B`
  (`PlacementDayEditor` duplicate check and `FilePlacementStore.SplitNames` both split on `/` and `,`).
- **Suggestions**: every name field is an `AutoCompleteBox` whose list is `KnownNames` — every distinct name ever
  saved, most used first (`IPlacementStore.LoadKnownNamesAsync`, read on activation and after import). It matches
  the whole field text, not the part after `/`.
- **Storage**: `admissions-placement.json` (v1; names as text, no person ids), `admissions-placement-rules.json`
  (v1), `placement-display.json` (preview shown/hidden). All local, atomic writes, never synced, never logged.
- **Settings** (`PersonalSyncSettingsView` + `PersonalSyncSettingsViewModel`): one scrolling page of panels
  (Appearance, Passdown Defaults, Calendar, Data Refresh, Personal Sync, Diagnostics, Application Updates,
  About) with a section list on the left that scrolls to each panel. Each panel has its own small view model
  exposed on the Settings view model (e.g. `WeatherOutlook`, `Appearance`). A roster panel fits this pattern.
- **Private events**: there is **no automatic private-event detection** in the application; only the manual
  Private Buyout switch in Passdown (owner decision D9, 2026-12-11). The brief lists "existing private event
  detection" as preserved functionality — nothing to preserve beyond the buyout switch. Flagged, not a change.
- **Week grid today**: 7 date columns, each cell stacking Open over Close (`AutoCompleteBox` each), a ⋯ menu per
  cell, Breaker / Float rows under the locations. Fixed row heights (60 px; Breaker 34 px) so the pinned location
  column lines up.

## 3. Performance findings (measured)

Measured with `dotnet tools/perf-benchmarks/bin/Release/net10.0/PerfBenchmarks.dll placement <scratch> 30`
(realized `PlacementView` in a 1280×860 headless Skia window; in-memory stores; a year of synthetic placements;
11 locations). macOS, Apple Silicon, 12 logical CPUs, .NET 10.0.11, Release. **Numbers describe this machine; a
Windows VM with software rendering will be slower. Not Windows evidence.** Medians (p95) after warm-up:

| Operation | Seven-day weeks | Mon–Tue closed |
| --- | --- | --- |
| Cold activation (Day, first realization) | 191 ms | 51 ms |
| Day: next / previous date | 68 ms (172) | 57 ms (68) |
| First switch to Week | 363 ms | 337 ms |
| **Week: next / previous week** | **464 ms (534)** | **470 ms (506)** |
| **Week: Show / Hide closed days** | — | **452 ms (560)** |
| Week ↔ Day switch | 227 ms (415) | 244 ms (409) |
| Overview and back | 232 ms (385) | 212 ms (368) |
| **Returning to Placement** (leave + come back, Week shown) | **454 ms (563)** | **465 ms (555)** |
| Typing a name into a Week cell (+ save) | 1.7 ms | 2.9 ms |
| Overview search keystroke (365 saved dates) | 12.8 ms | 13.1 ms |

Supporting measurements:
- One Week realizes **182 `AutoCompleteBox`es, 183 text boxes, 114 buttons and ~5,800 visuals**.
- Calendar month load (`db` benchmark, `OperationsCalendarService.LoadAsync`): **0.77 ms** median.
- Real placement file with a year of data (704 KB): one read and parse **2.6 ms**; known names **4.2 ms**.
- Each return to Placement re-reads the park hours (1 month load) and the placement file several times.

**Findings**
1. **The main cost is rebuilding the Week grid.** Every week step, Show closed days, view switch and return
   throws away all seven `PlacementDayEditor`s and every row/cell view model, clears the row collections and
   re-creates ~5,800 visuals, most of them inside 182 `AutoCompleteBox` templates. Typing is cheap (2 ms); the
   cost is purely re-templating. On a VM without GPU acceleration this is the likely source of the slowness.
2. **Returning to the section reloads everything**, even when nothing changed (store reads, hours cache cleared,
   grid rebuilt): ~460 ms here.
3. Day steps (57–68 ms) rebuild ~22 `AutoCompleteBox`es — within target here, likely not on the VM.
4. Not a bottleneck here: park hours (0.8 ms per month; never online — Placement only reads saved Calendar data),
   file reads (2–4 ms), rule evaluation, typing, search, saving. Hidden picture preview never renders (Phase 40C;
   covered by tests). Nothing writes when only switching views (flush saves only edited dates).
5. Not yet measured: Windows/VM rendering; retained memory over hours of use (heap after ~250 operations was 102 MB
   and did not grow between the two runs — a longer soak is planned in Milestone F).

## 4. Proposed architecture

### 4.1 Admissions Roster (Milestones B–C)

- **Model** (Application/Placement): `AdmissionsRosterMember(Id, DisplayName, Group, IsActive)` with
  `RosterGroup { SupervisorAndAbove, TeamLead }`; `AdmissionsRoster` (list + lookups by normalized name);
  `IAdmissionsRosterStore` port. Name normalization: trim, collapse inner spaces, case-insensitive.
- **Storage**: a new local file `admissions-roster.json` (format version 1) beside the placement files, written
  with the shared atomic writer behind a one-at-a-time gate; missing file = empty roster; unreadable or newer file =
  roster shown read-only with a message, never overwritten. Never synced, never logged, never packaged. The
  placement file is **not changed** (stays v1), so the roster adds no migration and a rollback build ignores it.
- **Identity and history**: placements keep the names as written. The roster is matched by display name at the
  moment of use; history is never rewritten. Renaming a member changes future suggestions only; Overview search
  keeps finding old dates by the old text (and finds new ones by the new name).
- **Two people with the same name**: display names must be unique on the roster. The bulk-add preview flags a
  name that matches an existing member ("already on the roster"), a near duplicate (same letters, different
  spacing/case) and blank or odd lines; to add a second person with the same name the user gives a distinguishing
  display name (for example a last initial). No extra personal fields.
- **Settings panel "Admissions Roster"** (new section in the Settings list, after Passdown Defaults): two groups
  (Supervisor & Above, Team Leads) each with its eligibility explained; search; add; rename; move between groups
  (promote); deactivate / reactivate; "Show inactive"; **Add several…** (paste one name per line, choose the group,
  preview then save). Its own small view model, exposed on the Settings view model like the existing panels.

### 4.2 Suggestions and eligibility (Milestone C)

- **One central rule** in Application: `PlacementEligibility.Check(locationId, fieldText, roster)` splits the field
  on `/` and `,` exactly as today, resolves each name, and returns per-name results. Admissions One (stable id
  `admissions-one`) requires **every** name to be an active Supervisor & Above member; any other location and
  Breaker / Float accept any text.
- **Commit boundary**: checked when the field is left (focus out / Enter / Tab), never per keystroke. An invalid
  Admissions One entry stays visible in the field with the message ("Admissions One requires Supervisor & Above"),
  is **not saved**, and leaving the date or view is held with the same message — the same behaviour as a failed
  save today — until it is corrected or cleared.
- **Suggestions**: built once from the cached roster and known names; per field: Admissions One → active Supervisor
  & Above only; other locations and Breaker / Float → active roster (both groups) first, then names used before
  that are not inactive roster members. They complete the name after the last `/` or `,`, so `A/B` keeps working.
  Nothing is read from disk while typing.
- **Copies** (Copy from previous, Copy week): `PlacementCopyPlanner` also skips Admissions One names that fail the
  rule and inactive roster members, and the result line reports them ("Not copied: Admissions One on Tue 8 — not
  Supervisor & Above").
- **Existing and imported records** are never changed. A saved Admissions One name that fails today's rule shows
  as a conflict ("Not on the Supervisor & Above roster") on today and future dates; past dates show the record as
  it is. Excel import keeps working as a historical import (no eligibility check on import; future dates it fills
  show the conflict).

### 4.3 Week grid (Milestone D)

- One row per location; each shown date = a grouped header (date + compact hours) spanning **two subcolumns,
  Open | Close**, with subcolumn labels in a second pinned header row; stronger separator between dates, hairline
  between Open and Close. Closed location on a date = one compact "Closed" spanning both subcolumns.
- **Breaker / Float**: a separate compact section under the locations with rows AM 1, AM 2, PM 1, PM 2 and one
  field per date spanning that date's two subcolumns (aligned with the dates above).
- Column widths: shown dates share the width; minimum ~92 px per subcolumn (≈ 184 px per date); seven dates
  scroll sideways with the location column pinned; date and Open/Close headers pinned vertically.
- **Lighter cells** (the main performance fix): a cell shows the name as text; it becomes a text box with
  suggestions only when focused (click, Tab, or arrow keys), so a Week holds a few dozen light text elements
  instead of 182 `AutoCompleteBox`es. Typing, Tab order and saving stay as they are. The ⋯ menu appears on hover,
  focus or selection and stays reachable by keyboard (context-menu key / Shift+F10).
- **Reuse instead of rebuild**: the seven day editors and row view models are kept and refilled when the week
  changes, so containers are reused rather than re-created; returning to the section reloads only when the store or
  hours changed (with the existing re-read of synced/imported data kept, but compared before rebuilding).
- Row heights grow with content (names wrap) while the pinned column stays aligned (row heights shared).

### 4.4 Roster panel (Milestone E)

A collapsible panel at the right of Day view (hidden at first; remembered in `placement-display.json` by adding
one field, older builds ignore it): summary ("9 of 14 roster members placed"), two groups, each member with
**Placed** (locations and Open/Close, Breaker / Float) or **Unassigned**, a person placed twice marked, filter
Assigned / Unassigned, and "Edit roster in Settings…". When the picture preview is also shown, the preview stays
below the table so the two do not share width; below ~1,100 px window width the panel overlays instead of
squeezing the table. Week view: not proposed in this phase (space).

### 4.5 Picture and Morning Message

Unchanged. The roster never appears in the picture or the Morning Message.

## 5. Milestones (each ends with tests + build; ◆ = visual checkpoint for owner review)

| | Scope |
| --- | --- |
| A | This audit, checkpoint, baseline, benchmark (done) |
| B ◆ | Roster model, store, Settings panel, bulk add, active/inactive; tests; renders of Settings (both groups, bulk add) |
| C ◆ | Central eligibility, roster suggestions (segment-aware), commit-boundary validation in Day and Week, copies; tests; renders of suggestions |
| D ◆ | Week grid: Open \| Close subcolumns, grouped headers, Breaker / Float section, light cells, reuse instead of rebuild; renders at 2 / 4 / 7 dates, all locations, long and multiple names, closed locations, Light / Dark, small window |
| E ◆ | Roster panel in Day view; renders hidden / shown |
| F | Remaining verified bottlenecks (returning to the section, Day steps); before/after benchmark on the same machine; soak run |
| G | Full partitions, clean build, data compatibility, docs/spec, LOCALTEST `RC16-Phase40D-LOCALTEST`, Windows checklist (VM and, if possible, a non-VM PC) |

## 6. Decisions needed from the owner

| # | Decision | Recommendation |
| --- | --- | --- |
| R1 | Roster in its own local file `admissions-roster.json`; placement file unchanged (no migration; rollback-safe) | Approve |
| R2 | People are matched to the roster by display name; history keeps the names as written (renames never rewrite history); same-name people get a distinguishing display name (e.g. last initial) | Approve |
| R3 | Invalid Admissions One entry: stays on screen with the message, is not saved, and leaving the date/view is held until fixed or cleared (like a failed save) | Approve |
| R4 | Until at least one active Supervisor & Above is on the roster, Admissions One accepts no new names (strict, as the brief says) and says "Add Supervisors in Settings → Admissions Roster" | Approve (alternative: enforce only once the roster has a Supervisor) |
| R5 | Typing a known **inactive** person into any other location or Breaker / Float: allowed (manual text), not suggested, not reactivated, with a quiet note "Inactive on the roster" | Approve |
| R6 | Saved Admissions One names that fail today's rule are kept; shown as a conflict on today and future dates, unchanged on past dates; Excel import is not checked (historical) | Approve |
| R7 | Week: Breaker / Float as its own section, one field per date per slot spanning Open \| Close | Approve |
| R8 | Week cells become text until focused (performance); ⋯ menu on hover/focus/selection | Approve |
| R9 | Roster panel in Day view only for now, remembered in `placement-display.json` | Approve |
| R10 | Phase id **40D**; local test build `RC16-Phase40D-LOCALTEST` | Approve |

## 7. Milestone B — Admissions Roster and Settings (implemented 2026-12-11)

- `Application/Placement/AdmissionsRoster.cs` — groups, members, the immutable roster (normalization, uniqueness,
  "/" and "," refused, add / rename / move / activate, bulk preview and add) and `IAdmissionsRosterStore`.
- `Infrastructure/Placement/FileAdmissionsRosterStore.cs` — `admissions-roster.json`, version 1, atomic, gated,
  never overwrites an unreadable or newer file. Placement files untouched (tested).
- `Desktop/Services/AdmissionsRosterState.cs` — the one in-memory copy (read once; saved, then made current).
- `Desktop/ViewModels/AdmissionsRosterSettingsViewModel.cs` and the `AdmissionsRosterSection` panel in
  `PersonalSyncSettingsView.axaml` (nav entry after Passdown Defaults); DI in `App.axaml.cs`.
- Tests: `AdmissionsRosterTests` (18, Application), `AdmissionsRosterStoreTests` (7, Infrastructure),
  `Phase40DRosterSettingsTests` (13, UI). Two existing markup tests updated for the new section: the Settings nav
  order now includes Admissions Roster, and the Appearance markup slice cuts out the roster panel so its checks
  cover exactly what they did before. The real-window layout tests caught the add row clipping at 960×640; the group
  choice moved to its own line and they pass.
- Visual fixtures `P40D-Roster`, `P40D-RosterEmpty`, `P40D-RosterInactive`, `P40D-RosterBulk`,
  `P40D-RosterDuplicate` (synthetic roster in memory). Placement does not use the roster yet (Milestone C).

## 8. Milestone C — suggestions and the Admissions One rule (implemented 2026-12-11)

- `Application/Placement/PlacementEligibility.cs` (check, filter for copies, suggestion lists); `PlacementCopyPlanner`
  takes the roster and marks what it leaves out.
- `Desktop/ViewModels/PlacementNameContext.cs`; `PlacementRowViewModel` / `PlacementBreakerViewModel` (saved text per
  shift, blocked entries, `NameNote`, suggestions); `PlacementDayEditor` (`CurrentDay` writes only allowed text,
  `HasBlockedEntries`, `ShowProblems`, `MarkSaved`, `RefreshNames`); `PlacementViewModel` (roster, held flush, copy
  result line "Left out by the roster"); `Presentation/PlacementNameCompletion.cs`; `PlacementView` (suggestion lists
  per field, outlines, Day note line, Week tooltip, `LostFocus` commit); DI passes the roster to Placement.
- Decisions applied: R3 (held, not saved), R4 (no Supervisors yet → no new Admissions One names, pointer to Settings),
  R5 (inactive elsewhere: note only), R6 (saved entries kept; flagged today and later once the roster has a Supervisor;
  Excel import not checked). Leaving the section or closing the app saves everything else and drops only a blocked entry.
- Tests: `PlacementEligibilityTests` (19, Application), `Phase40DPlacementRosterTests` (19, UI) and one realized test in
  the run-alone `Phase15ERealWindowLayoutTests.Phase40DPlacement.cs` — a real `PlacementView` where typing "Synthetic Rivera/Pat", Down and Enter gives "Synthetic Rivera/Synthetic Patel", and
  leaving the Admissions One field shows its reason). Navigation after activation reads the roster file once (tested).
- Visual fixtures `P40D-DayNotAllowed`, `P40D-DayHeld`, `P40D-DaySavedConflict`, `P40D-WeekNotAllowed`,
  `P40D-DaySuggestions`, `P40D-DaySuggestionsA1` (the suggestion pop-up itself is not captured by headless renders;
  it is covered by the realized test).

## 9. Milestone D — Week grid with Open | Close side by side (implemented 2026-12-11)

- `Desktop/Controls/PlacementNameSlot.cs` (text until focused, R8); `PlacementView.axaml` Week grid rebuilt (date groups
  with Open | Close subcolumns, one "Closed" per closed location-date, ⋯ on hover/focus, Breaker / Float section, R7);
  `PlacementRowViewModels.cs` (`PlacementWeekRowHeight`, row `Height` that grows with names, `Detach`);
  `PlacementViewModel` (`WeekMinShiftWidth` 92, `WeekHeaderHeight`, `WeekSectionHeight`, `DetachWeekRows`).
- Found by the new realized test and fixed before review: leaving a Week cell must not clear what was typed (the box is
  now unbound before it is removed).
- Measured with the same benchmark and fixtures on the same Mac (not Windows evidence; medians, Milestone A → D):

| Operation | Seven-day weeks | Mon–Tue closed |
| --- | --- | --- |
| Visuals realized by one Week | ~5,800 → 1,615 (AutoCompleteBoxes 182 → 0) | same |
| First switch to Week | 363 → 280 ms | 337 → 147 ms |
| Week: next / previous week | 464 → 219 ms | 470 → 159 ms |
| Week: Show / Hide closed days | — | 452 → 165 ms |
| Week → Day switch | 227 → 128 ms | 244 → 119 ms |
| Returning to Placement (Week shown) | 454 → 181 ms | 465 → 152 ms |
| Typing a name into a Week cell (+ save) | 1.7 → 1.8 ms | 2.9 → 1.0 ms |

  The grid is still rebuilt on each week step; reusing it is Milestone F.
- Tests: realized `WeekGrid_CellsAreTextUntilFocused_SideBySide_AndLeavingCommits` (run-alone class). Fixtures
  `P40-Week`, `P40C-WeekShowClosed`, `P40D-WeekNotAllowed` (now types through a Week cell) at 1280×860 and 960×640.

## 10. Milestone E — roster panel in Day view (implemented 2026-12-11)

- `Application/Placement/PlacementRosterStatus.cs` (who is placed where; pure); `PlacementDisplayPreferences`
  + `FilePlacementDisplayPreferenceStore` gain `IsRosterPanelVisible` (optional field; older files read as hidden).
- `Desktop/ViewModels/PlacementRosterPanelViewModel.cs`; `PlacementViewModel` (panel state, toggle, refresh hooks,
  `EditRosterRequested` after a flush); `MainViewModel` opens Settings and `PersonalSyncSettingsViewModel.RequestSection`
  scrolls to Admissions Roster; `PlacementView` (`DayLayout` grid, panel, Roster button, Actions item, overlay below
  1,000 px section width).
- Tests: `PlacementRosterStatusTests` (3), `PlacementDisplayPreferenceStoreTests` (+1), `Phase40DPlacementRosterTests`
  (+3: hidden at first and remembered, follows typing but not a refused entry, filter, roster change; Edit roster saves
  first and waits for a held entry). The shell route to Settings is covered by the `P40D-RosterPanelEditRoster` fixture.
- Fixtures `P40D-RosterPanel`, `-RosterPanelUnassigned`, `-RosterPanelEmpty`, `-RosterPanelEditRoster` (1280×860 docked,
  960×640 overlay; Light and Dark).

## 11. Milestone F — reuse instead of rebuild; measured (implemented 2026-12-11)

- Where the time went (benchmark split added: view models vs layout and rendering): after Milestone D a week step was
  ~22 ms of view-model work and ~200 ms of re-creating the grid's controls. So the fix is to keep the controls.
- `PlacementDayEditor.MoveTo` + `Load` keep rows for unchanged locations (`PlacementRowViewModel.Reload`);
  `PlacementViewModel` reuses the Day editor on a date step and the seven Week editors on a week step or return, and
  `LayOutWeek` keeps the grid when it still fits (`GridStillFits`). A change of shown locations or dates rebuilds as before.
- Measured on this Mac, same benchmark and fixtures, medians (not Windows evidence):

| Operation | A (audit) | D | F |
| --- | --- | --- | --- |
| Week: next / previous week (seven-day / Mon–Tue closed) | 464 / 470 ms | 219 / 159 ms | **25 / 6 ms** |
| Returning to Placement, Week shown | 454 / 465 ms | 181 / 152 ms | **4–8 / 3 ms** |
| Day: next / previous date | 68 / 57 ms | 128–138 / 64 ms | **10 / 3 ms** |
| Day → Week switch | 227 ms (both directions mixed) | 128 ms (mixed) | 141–150 ms (unchanged) |
| Week → Day switch | — | — | 75–119 ms (unchanged within noise) |
| Typing a name into a Week cell (+ save) | 1.7 ms | 1.8 ms | 1.6 ms |

  Show / Hide closed days now measures 0.3 ms, but in this fixture every closed date has names, so the toggle hides
  nothing; it is not claimed as an improvement. Switching between views still builds the other view (not in the approved
  scope; a possible later step).
- Soak (seven-day fixture): 150 cycles = 1,200 operations (week steps, Day steps, typing and saving, leaving and
  returning) in 37 s; managed heap 102 → 93 MB after collection; window visuals 1,881 → 1,881. No growth.
- Tests: `Phase40DPlacementReuseTests` (4: week step refills the same grid with the other week's names, headers,
  automation names and row heights and saves nothing; per-date Today and saved-conflict flags; rebuild when a hidden
  location appears; Day step refills and later typing saves to the new date) and a realized
  `WeekGrid_StepKeepsTheControls_AndShowsTheOtherWeek` (same slots, same visual count, new names).

## 12. Milestone G — validation and local test package (2026-12-11)

- Diff review: dependency direction unchanged (Application: roster, eligibility, roster status, preference field;
  Infrastructure: roster store and the preference field; Desktop composes; no Documents change). Code-behind holds
  focus, layout and scrolling only. Logs carry exception types or a file version, never names. No real names in
  tests, fixtures or docs. `FilePlacementStore.cs` and `PlacementModels.cs` are unchanged from `7f36f54`, so the
  placement file and a rollback build are unaffected; the roster file is new and simply unread by older builds.
- Clean Release build (`--no-incremental`): 0 warnings, 0 errors. Full deterministic partitions **6,850 passed,
  0 failed**: Domain 504, Application 1,604, Infrastructure 1,522, Documents 676, UI mixed 2,268,
  OperationsCalendarViewTests 35, Phase15ERealWindowLayoutTests 165, RealWindowStartupTimingTests 2,
  SpellCheckNavigationLifecycleTests 7, Phase21DMathEditorWindowTests 4, Phase33PreviewWindowTests 63 (+90 over the
  6,760 baseline). Repository guards 31 passed. Not Windows validation.
- LOCALTEST package (local only, not a release):
  `artifacts/local-test/RC16-Phase40D-LOCALTEST/LOCAL-ONLY-RC16-Phase40D-LOCALTEST-win-x64.zip`, shown as
  `0.1.0-rc.16-LOCALTEST.phase40d` (source `<Version>` still `0.1.0-rc.15`, not bumped), SHA-256
  `92eb424da982eb7f0740b1dab2b5581e14b71f309dfeb7394cf9ac81c7735cd8`, 73.7 MB, 308 files; built from the uncommitted
  working tree on `7f36f54` (the marker file says so). Release-content validation and `RealReleaseZip` passed; it
  contains no placement, rules, roster or preference files. All 42 files under `artifacts/releases/` re-hashed
  unchanged.

## 13. Windows checklist (pending — owner)

Use `LOCAL-ONLY-RC16-Phase40D-LOCALTEST-win-x64.zip`. Extract it to a new folder and run
`Carowinds.Passdown.Desktop.exe`; Settings → About shows `0.1.0-rc.16-LOCALTEST.phase40d`. Your placements, rules and
settings are kept (no file format changed); the roster starts empty until you add people.

1. **Roster in Settings:** Settings → Admissions Roster. Add a few Supervisor & Above and Team Leads, one at a time
   and with Add several… (paste a list; the preview flags duplicates). Rename one, move one between groups,
   deactivate one; Show inactive brings it back. Close and reopen the app: the roster is kept.
2. **Suggestions:** in Day view, type the start of a name in Admissions One — only active Supervisor & Above appear.
   In another location both groups appear (then older names). Type "Name/Ot": the suggestion completes the second
   person and keeps the first. Arrow keys, Enter, Escape and Tab behave normally.
3. **Admissions One rule:** type a Team Lead in Admissions One and press Tab: red outline and "Not saved."; try the
   next date or Week: the app stays and says why. Fix or clear it: moving works. Type an inactive person in another
   location: a quiet note only.
4. **Saved earlier:** with a Team Lead already saved in Admissions One on a future date (e.g. from before the roster
   or the Excel import), that date shows the amber "Saved earlier — …" note; a past date does not.
5. **Copies:** Copy from previous date / Copy week to next week leave out names the roster doesn't allow there and
   the message lists them under "Left out by the roster".
6. **Week grid:** each day shows Open | Close side by side; a closed location is one "Closed"; Breaker / Float is its
   own section. Click or Tab into a cell to type (suggestions as in Day); two people show one per line and the row
   grows. Hover a cell for the ⋯ status menu. Narrow window: scrolls sideways with locations and dates pinned.
7. **Speed (the main reason for this phase):** on the VM, step weeks back and forth, step days, switch to Passdown
   and back to Placement. Note whether it feels immediate or what still lags (switching Day ↔ Week builds the other
   view and may still take a moment).
8. **Roster panel:** Day view → Roster button. It lists who is placed where and who is unassigned; the filter works;
   it updates as you type. Make the window narrow: it lies over the table instead of squeezing it. "Edit roster in
   Settings…" opens Settings at Admissions Roster. Close and reopen: the panel's on/off is remembered.
9. **Picture and Morning Message:** Copy Picture and the Morning Message picture show no roster groups or badges.
10. **Closing mid-edit:** type in Day or Week and close the app at once; reopen: the names are there (a refused
    Admissions One entry is not).
11. Check at 100%, 125% and 150% display scaling, Light and Dark.
12. Optional rollback check: run `RC16-Phase40C-LOCALTEST` on the same Windows account — placements are all there
    (the roster file is simply not used); reopen this build: the roster is back.

Report each item as pass, or what you saw.

## 14. Phase close review (2026-12-11)

- Branch `feature/admissions-placement`; reviewed source baseline: working tree on `7f36f54` with the uncommitted
  Phase 40D changes listed by `git status` (plus the unrelated staged `docs/phase38a-github-repository-file-audit.md`,
  untouched). Rollback checkpoint `checkpoint/pre-placement-roster` = `7f36f54`.
- Schema and formats: SQLite schema unchanged (18); no sync, draft, snapshot or migration change. New local file
  `admissions-roster.json` (version 1). `placement-display.json` gains the optional `IsRosterPanelVisible`.
  `admissions-placement.json` and `admissions-placement-rules.json` unchanged.
- Outstanding: Windows checklist (§13); Week ↔ Day switches are not faster (out of approved scope); the suggestion
  pop-up is not captured by headless renders (covered by a realized test); performance numbers are from this Mac.

## 15. Post-implementation UI polish (owner request 2026-12-11)

Requested after G as a small, targeted refinement ("Admissions Placement — Post-Implementation UI Polish"). Before it,
the uncommitted 40D working tree (the `RC16-Phase40D-LOCALTEST` source) was saved to
`artifacts/checkpoints/pre-placement-polish/` (patch of tracked files against `7f36f54`, archive of the untracked files,
restore steps in its README); `checkpoint/pre-placement-roster` = `7f36f54` is unchanged.

**Hidden locations in Week — behaviour before this change (read from source).** `ShownLocations` gave the seven editors
every visible location plus each hidden location that had names *or a saved Closed choice* on *any of the seven
loaded dates*, and every one became a grid row. So a hidden location whose only record was a Closed tick on a park-closed
date that Week hides (closed, nothing placed) still showed as a row across the shown dates with nothing in it. Day view
used the one date only, which was already right. A hidden location is never shown merely for being seasonally or
rule-closed: those closures come from the rules file and are not records on the date.

**Change.** The editors still load the same locations (so nothing is dropped from memory or the file, and Show closed
days needs no reload), but `LayOutWeek` makes a hidden location a grid row only when a *shown* date has names or a saved
Closed choice for it. Visibility settings, historical placements and the rules are untouched.

Other changes:

| Area | Change |
| --- | --- |
| Roster panel | Day view only: the Actions → Show / Hide roster panel item is gone from Week and Overview (`IsRosterPanelCommandAvailable`), and the command does nothing there; the panel host is collapsed outside Day and builds nothing. The Day choice (`placement-display.json`) is kept and restored. Week suggestions and the Admissions One rule are unchanged. |
| Week grid | 2 px line between dates (header and body), a shorter Open \| Close hairline, every other date lightly tinted; name padding trimmed and `WeekMinShiftWidth` 92 → 100 so more of a name fits (full name in the tooltip and the field while editing). Structure, inline editing, pinned column and headers, closed-day hiding and Breaker / Float unchanged. |
| Week summary | "2 operating days · 5 closed days" (+ "N days not known") over all seven dates from park hours: buyout and manual hours are operating, unknown is never closed; replaces "N assigned · M closed" locations. Typing no longer recomputes it. |

Tests: `Phase40DPlacementPolishTests` (9: roster command Day-only and the Day choice restored, no roster → not offered,
Week keeps suggestions and refuses a Team Lead in Admissions One, six summary cases covering buyout / manual / not
checked / not published / unavailable); `PlacementViewModelTests` — the two 40C location-count summary tests replaced by
`WeekSummary_CountsOperatingAndClosedDates_NotLocations_AndTypingLeavesIt` and the new
`WeekGrid_HiddenLocation_ShowsOnlyWhenAShownDateHasNamesOrASavedClosure`. Renders (Light / Dark, 1280 × 860 and
1920 × 1040; `P40-Week`, `P40C-WeekShowClosed`) reviewed; headless renders are not Windows evidence.

Measured on this Mac (benchmark `placement`, 12 rounds; not Windows evidence): seven-day week step 33–42 ms (25 ms in
§11's run; 35 ms with the date tint removed, so the tint is not the cause), Mon–Tue closed week step 8 ms, return to
Placement 3–4 ms, typing 1.2–1.8 ms, Week → Day 86–142 ms, Day → Week 130–158 ms; soak 360 cycles, heap 93.3 → 93.6 MB,
visuals 1,881 → 1,881. These are within this machine's run-to-run spread; no performance change is claimed.

Validation: clean Release build (`--no-incremental`) 0 warnings / 0 errors; full deterministic partitions **6,859
passed, 0 failed** (Domain 504, Application 1,604, Infrastructure 1,522, Documents 676, UI mixed 2,277,
OperationsCalendarViewTests 35, Phase15ERealWindowLayoutTests 165, RealWindowStartupTimingTests 2,
SpellCheckNavigationLifecycleTests 7, Phase21DMathEditorWindowTests 4, Phase33PreviewWindowTests 63); repository guards
31 passed. Not Windows validation.

LOCALTEST package (local only, not a release):
`artifacts/local-test/RC16-Phase40D1-LOCALTEST/LOCAL-ONLY-RC16-Phase40D1-LOCALTEST-win-x64.zip`, shown as
`0.1.0-rc.16-LOCALTEST.phase40d1` (source `<Version>` still `0.1.0-rc.15`), SHA-256
`00aa3e1e55167f4d80306fdcee6cfabff4cf557279d702b555573fb5f0b08259`, 73.7 MB, 308 files, built from the uncommitted
working tree on `7f36f54`; release-content validation and `RealReleaseZip` passed; no placement, rules, roster or
preference files inside. The `RC16-Phase40D-LOCALTEST` ZIP and all 42 files under `artifacts/releases/` re-hashed
unchanged. It replaces the 40D package for testing: run §13 with it, plus:

13. **Roster panel only in Day:** in Day, Actions shows Show / Hide roster panel and the Roster button works. Switch to
    Week and to Overview: Actions has no roster item and nothing appears. Back in Day the panel is as you left it.
    In Week, typing still suggests names and Admissions One still refuses a Team Lead.
14. **Week look:** dates are separated by a clearer line, Open | Close by a lighter one, and every other date is lightly
    shaded; Light and Dark both read well. Hover a shortened name: the full name shows; click into it: the field shows
    it all. A two-day and a seven-day week both look right; a seven-day week still scrolls sideways when narrow.
15. **Week summary:** reads like "2 operating days · 5 closed days"; a buyout or manual-hours date counts as operating,
    and a date with hours not yet known says "not known", never closed. Show / Hide closed days still works.
16. **Hidden locations:** a hidden location with names on a shown date still appears (marked "Hidden location"); one
    with nothing on the shown dates does not. Nothing is deleted, and Edit locations still lists it as hidden.

**Product specification:** Updated — §24A.14 Admissions Roster (R1–R10 approved 2026-12-11; roster, Settings,
suggestions, the Admissions One rule, the Week grid, the roster panel and the performance work implemented; the 2026-12-11 polish request — roster panel Day-only, Week grid lines and widths, operating-day summary, hidden-location rows — recorded in §24A.4 and §24A.14; Windows validation pending).

**Architecture documentation:** Updated — `docs/architecture.md`, `data-and-persistence.md`,
`domain-and-application.md`, `desktop-ui.md` (roster file, model and port, shared state, Settings section, eligibility,
name context, held saves, suggestion completion, Week name cells and row heights, roster panel and its preference field, refill-instead-of-rebuild); the opt-in
benchmark is documented in `tools/perf-benchmarks/README.md`.

## 16. Owner Windows acceptance (added 2026-12-11, RC.16 close-out)

The owner confirmed that Admissions Placement works on Windows. This is recorded as **overall owner acceptance** of the
Phase 40D work (Admissions Roster, side-by-side Week grid, Placement performance and the §15 polish). The owner did not
report the §13 checklist item by item, so no individual checklist step is recorded as passed, and no Windows timing
measurement of the performance work is recorded. The latest package for this phase is `RC16-Phase40D1-LOCALTEST`
(SHA-256 `00aa3e1e55167f4d80306fdcee6cfabff4cf557279d702b555573fb5f0b08259`, re-verified on disk); every later
LOCALTEST of this branch also contains this work. Recorded in the RC.16 development close-out (`docs/rc16-development-closeout.md`).
