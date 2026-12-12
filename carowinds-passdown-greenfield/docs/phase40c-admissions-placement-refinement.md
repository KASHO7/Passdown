# Phase 40C — Admissions Placement refinement and location operating rules

Status: **Milestones A–G implemented locally (uncommitted). Visual checkpoints C (picture), D (Day), E
(Week) and F (Overview) owner-accepted 2026-12-11 ("Looks good, go"). LOCALTEST `RC16-Phase40C-LOCALTEST`
built; Windows validation (§9) and owner acceptance pending. Nothing committed, merged, pushed, tagged,
signed or published.** Owner approved decisions D1–D9 on 2026-12-11
("Approve all"). Checkpoint: the Phase 40 redesign was committed as `63290e4` and local branch
`checkpoint/pre-placement-refinement` points at it (D1). Nothing pushed, merged, tagged or published.

## 1. Audit (2026-12-11)

### Repository state

| Item | Finding |
| --- | --- |
| Branch | `feature/admissions-placement` (local only; not on `origin`) |
| HEAD | `3378235` Phase 40 first version (overlay) — owner-tested on the Windows VM |
| Uncommitted | The whole Phase 40 **redesign** (sidebar section, Week/Day/Month, picture in the Morning Message): 36 modified files + untracked `PlacementDayEditor.cs`. It is the code shown in the current app and the baseline for this phase. LOCALTEST `RC16-Phase40b-LOCALTEST` was built from it; its Windows checklist is still open. |
| Staged, unrelated | `docs/phase38a-github-repository-file-audit.md` (Phase 38A) — left alone |
| Checkpoints | `checkpoint/pre-admissions-placement` (= `df60b38`, before any placement); `checkpoint/pre-morning-message-v2`. **No checkpoint holds the redesign** — it exists only in the working tree. |
| Version / schemas | `0.1.0-rc.15`; SQLite 18, Draft 4, Snapshot 2, Sync 1 |

### Baseline (macOS, Release, `Category!=LiveSmoke`; not Windows validation)

Clean build 0 warnings / 0 errors. Domain 504, Application 1,531, Infrastructure 1,500, Documents 669,
UI mixed 2,197, plus the six run-alone classes — see §7 for the full table. Matches the 6,674 recorded for
the redesign.

### Current Placement implementation (redesign, uncommitted)

| Concern | Where | Notes |
| --- | --- | --- |
| Models / port | `Application/Placement/PlacementModels.cs` | `PlacementLocation(Id, Name, IsHidden)`, `PlacementAssignment(LocationId, Open, Close, IsClosed)`, `PlacementDay` (assignments + exactly four breakers), `IPlacementStore` |
| Storage | `Infrastructure/Placement/FilePlacementStore.cs` | One local file `admissions-placement.json` (v1): `Locations[]`, `Dates{yyyy-MM-dd → {Assignments, Breakers}}`. Atomic writes, serialized; refuses to overwrite an unreadable file; no expiry; outside Sync. |
| Import | `XlsxPlacementWorkbookReader`, `PlacementLocationMatcher` | Fills empty dates only (`SaveDaysIfEmptyAsync`) |
| Picture | `Documents/Placement/PlacementTable.cs`, `PlacementImageRenderer.cs` | QuestPDF → PNG, 520 pt portrait list, 192 dpi |
| Colours | `PlacementTableBuilder.ColorsFor` | **Not stored.** Defaults by id; custom locations take a palette colour *by position*, so reordering custom locations changes their colours. |
| Hours | `Desktop/Services/PlacementServices.cs` `PlacementHoursSource` | Reads `IOperationsCalendarService` month by month, collapses it to `PlacementHours(text, IsClosed, IsKnown, Avenue, NorthGate)` — buyout / manual / not-published distinctions are thrown away. Cache cleared on each section activation. |
| Section | `PlacementViewModel` (994 lines), `PlacementDayEditor`, `PlacementRowViewModels`, `PlacementView.axaml` | Week default; amber "unfilled" tint and "N spots still to fill" summary; Month calendar with All set / N to fill chips; Edit locations and Import as header buttons; picture preview always shown in Day. |
| Morning Message | `AssociateViewModel.LoadPlacementTableAsync` | Builds its **own** `PlacementTable` (second call site) for the Passdown date. |

### Existing operating-hours capability (to reuse — no new hours system)

| Capability | Where it lives | What Placement can use |
| --- | --- | --- |
| Published hours | official park-hours cache → `AssociateParkHoursComposer` | yes |
| Manual park hours | per-date **Passdown draft** (`ManualHoursOverride`) | yes (`EffectiveHours.IsManualOverrideApplied`) |
| Park buyout | per-date **Passdown draft** (`PrivateBuyoutOverride` with hours + details) | yes (`IsPrivateBuyoutApplied`); buyout wins over an official Closed |
| AVE / NG opening overrides | per-date **Passdown draft** (`AvenueOpeningOverride`, `NorthGateOpeningOverride`) | yes (`IsAvenueOverridden`, `IsNorthGateOverridden`) |
| Effective precedence | `Domain/Hours/ParkHoursCalculator` (spec §8.2) | the only hours engine |
| Classified state | `OperationsCalendarService.ClassifyOperatingState` → `Open / CustomHours / PrivateBuyout / Closed / NotPublished / Unavailable / NotChecked` | yes — this is the "effective operational schedule" |
| Waterpark hours | `AssociateParkHoursView.WaterparkOpening/Closing` (when published) | informational |

**Gaps you should know about (not bugs; facts):**

1. **There is no automatic private-event detection.** The only private-event mechanism is the manual *Private Buyout* override in that date's Passdown draft. A date the official site shows as closed for a private event reads "Park closed" everywhere until someone turns on Private Buyout for it. Placement will honour the buyout; it cannot detect an event on its own. Adding detection would be retrieval work (official-source change) and is outside this phase unless you ask for it.
2. **Overnight hours are not modelled.** `ParkHoursCalculator` has no past-midnight concept (only show times do). Placement will display hours exactly as the app does; no change.
3. **All overrides live in the Passdown draft of that date.** Editing them means editing that date's draft. Doing that from Placement without switching the Passdown date would need a second writer to the draft table, which bypasses the draft's autosave/conflict protection. See decision D5.

## 2. Proposed architecture

Guiding principle (yours): the app decides when the park operates; Placement decides which locations
operate; the user decides who works.

### 2.1 Effective operating day (Milestone A)

- Replace the lossy `PlacementHours` with a richer `PlacementOperatingDay` built from the calendar's
  existing `OperationsCalendarDay` (`OperatingState` + `AssociateParkHoursView`): state, hours text, buyout
  flag and details, manual-hours flag, AVE/NG times and whether each is overridden, waterpark hours.
- Formatting stays in `ParkHoursPresentation` (no second formatter). The operating-day value object
  itself goes in Application so Documents (picture header) and the rule evaluator can use it.
- Add one read-only range method to the existing `IOperationsCalendarService`
  (`LoadParkHoursAsync(from, to)`) that reuses its existing private range composer, so Week/Overview can
  load a span without composing notes and Passdown status for a whole month grid. No HTTP is reachable.
- "Operating" for Placement = `Open`, `CustomHours`, `PrivateBuyout`. `Closed` = confirmed non-operating.
  `NotPublished / NotChecked / Unavailable` = **unknown** — never treated as closed, never given invented hours.

### 2.2 Location operating rules (Milestone B)

Pure Domain/Application evaluator; no I/O.

**Rule types** (UI labels → one stored shape):

| UI choice | Meaning |
| --- | --- |
| Manual | No automatic status. (Default for every location not listed below.) |
| Follows park operations | Operates on every operating day (incl. buyouts and manual-hours days); closed on confirmed closed days; *unknown* when park status is unknown. |
| Selected weekdays | As above, only on the chosen weekdays. |
| Seasonal | One or more date ranges, each with its own weekdays. Optional "only when the park operates" (on by default). The last range may be open-ended. Outside every range → closed. |
| Closed until reopened | Closed with no end date until the user changes it. Distinct from Hidden (Hidden = not offered at all; Closed = still listed, shown Closed). |

**Initial rules:** Access Control (1220), Guest Services (1230), Toll Plaza (1260) → Follows park.
Waterpark Gate (1250) → Seasonal **with no ranges filled in** (you enter this year's dates; nothing
invented) — until you do, it shows "Seasonal — no season dates set" and behaves as Manual. Everything else → Manual.
Matched by stable id (`access-control`, `guest-services`, `toll-plaza`, `waterpark-gate`), never by name.

**Manual exceptions:** Open / Closed / Follow automatic rule, for one date or a date range, set from Day
or Week without going to Settings.

**Precedence (deterministic):**
1. Single-date exception (an existing per-date **Closed** tick counts as this — existing data keeps its meaning).
2. Date-range exception; if several overlap, the **shortest** range wins, then the **most recently created**.
3. The location's rule (version in effect on that date — see 2.4).
4. Effective park state as an input to rules 3.

The evaluator returns status (Operating / Closed / Unknown / Manual) **plus a reason**
("Closed — outside Waterpark season (last day Sep 7)", "Open — exception for Oct 3 private event").

**Status vs assignment are separate:** auto-open never adds names; empty never means closed or
"missing staff"; an auto-closed location that already has names is shown as a **conflict** ("Assigned,
but closed by its season rule — Keep open for this date / Clear names") and the names are never removed
silently. New typing into an auto-closed location is blocked until the user opens it for that date.

### 2.3 Storage (D2 — needs your approval)

- `admissions-placement.json` stays **exactly v1** (assignments, breakers, locations, Closed ticks).
- New sidecar file **`admissions-placement-rules.json`** beside it (same local folder, never synced, same
  atomic writer and "never overwrite an unreadable file" rule): per-location colour, rule versions,
  seasonal ranges, and the Open/Follow/range exceptions.
- Why a sidecar: the current build rewrites the main file from its own record type. If new fields were
  added to the main file and you rolled back to the Phase40b build, its next save would silently drop
  them. With a sidecar, the old build never touches the rules; reinstalling the new build picks them up.
  Rollback loses nothing; assignments are never at risk.
- Colours: on first run the current computed colours are written once to the sidecar, so they stop
  shifting when custom locations are reordered. (A colour picker is not proposed — say if you want one.)
- Missing sidecar → defaults above. Unreadable sidecar → rules treated as Manual for display, saves refused
  with a message; the main file is unaffected.

### 2.4 History integrity (D3 — needs your approval)

**Effective-dated rule versions.** Changing a location's rule creates a new version effective from today
(or a date you pick); earlier dates keep evaluating with the version that applied then. Seasonal ranges
are absolute dates, so next year's season never alters this year's. Exceptions in the past are kept.
Result: a 2026 placement re-opened in 2028 shows the same Closed/Open picture it had, with no daily
snapshot records. (Alternative considered: writing a status snapshot into each saved date — rejected
because it changes the main file and goes stale for dates saved in advance.)

### 2.5 Copying with rules (Milestone E)

- Copy from previous and Copy week: destination evaluated with its own park state and location rules.
- Not copied: names into locations closed on the destination; anything onto confirmed non-operating
  destination dates (buyout / manual-hours / unknown-hours dates are eligible).
- Per-date Closed ticks are **not copied** (they are per-date exceptions; the destination's rules decide) — D7.
- Existing destination placements are still never overwritten.
- Result line, e.g. "Copied 3 dates. 1 date already had a placement (kept). Skipped Waterpark Gate on 2 dates (closed for the season); skipped Mon–Fri (park closed)."

## 3. Workspace changes

**Day (default view).** Title, ‹ date › Today, effective hours (+ buyout / manual / AVE / NG only when they
apply), Day / Week / Overview tabs. Location table: colour bar · location · Open · Close · Status
(Assigned / Open (rule) / Closed (reason) / —). Neutral empty fields (amber tint removed); duplicate
warnings kept. Filter: All / Assigned / Unassigned / Closed (a row being edited stays visible until focus
leaves it). Breaker / Float AM 1–PM 2 row. Factual summary ("4 assigned · 1 closed · 3 open by rule").
Copy Image primary; Actions menu: Copy from previous, Show/Hide image preview, Import from Excel, Edit
locations and rules. Preview hidden by default, remembered in a new local preference file
(`placement-display.json`, existing preference-store pattern), debounced render.

**Week.** Confirmed closed dates hidden by default with "Show closed days"; never hidden: buyout,
manual-hours, unknown-hours dates, or dates that already hold placement. Summary line names hidden dates.
Remaining columns share the width; seven days scroll horizontally with the location column pinned and
date headers pinned vertically; minimum readable column width; separate Open/Close fields; Breaker row;
date header opens Day. Actions: Copy week to next week, Import, Edit locations and rules.

**Overview (replaces Month).** Upcoming / History, month navigation, one search box (employee, location,
date). Chronological list with factual status (Not started / Placement saved · 4 assigned · 1 closed),
selected-date detail panel, Open placement → Day on that date (Passdown date untouched). History is
searched in memory from the local file (it is small — one year ≈ 200 dates) and the list is virtualized
and paged by month.

**Edit locations and operating rules.** Extends the current editor: each location row expands to rule
type, weekdays, seasonal ranges (add/remove), "Closed until reopened", and a list of its exceptions.

**Picture (Milestone C).** Landscape board, white background, compact navy header (title, full date,
effective hours, buyout/AVE/NG lines only when they apply), soft location tint panels with Open | Close
side by side, names more prominent than labels, compact Closed chips, full-width Breaker / Float footer
with all four slots. 2 columns for small/medium, 3 for large, rows grow; aiming ~2.2–2.5 : 1 for small days
but height always grows — nothing truncated or shrunk. Included: locations with any name, explicitly or
automatically closed locations. Excluded: empty, not-closed locations. Same QuestPDF engine and Lato
font (no new dependency); one table builder shared by Placement and the Morning Message. Ten reference
renders for your review before the renderer is called done.

## 4. Decisions needed from you

| # | Decision | Recommendation |
| --- | --- | --- |
| D1 | **Checkpoint.** The redesign exists only as uncommitted changes. To have a real rollback point I need to commit it (excluding the unrelated staged Phase 38A file) and create branch `checkpoint/pre-placement-refinement` at that commit. Local only — no push. | Approve |
| D2 | Rules in a sidecar file `admissions-placement-rules.json`; main file unchanged (2.3) | Approve |
| D3 | Effective-dated rule versions for history (2.4) | Approve |
| D4 | Spec changes: retire Month, Day becomes default, picture restyle un-deferred, and "scheduling rules" removed from §24A.9 out-of-scope (location *availability* rules only; employee scheduling stays out of scope) | Approve |
| D5 | Hours overrides from Placement: show them read-only with an **"Edit hours in Passdown…"** action that deliberately opens Passdown on that date (the one place the Passdown date changes, because you asked it to). A Placement-side editor writing other dates' drafts is not proposed. | Approve read-only + link |
| D6 | Names on an auto-closed location: picture shows the names (not "Closed") until you resolve the conflict, so staff are never hidden | Approve |
| D7 | Copies do not carry per-date Closed ticks; destination rules decide | Approve |
| D8 | Morning Message: it gets the new landscape board automatically (one renderer). The embedded width rises from 600 px to ~760 px so names stay readable in Teams. | Approve |
| D9 | Private-event auto-detection stays out of scope (only the existing Buyout override) | Confirm |

## 5. Milestones (each ends with tests + build; visual checkpoints marked ◆)

| | Scope | Main files |
| --- | --- | --- |
| A | Checkpoint (D1); `PlacementOperatingDay`; calendar range read; integration tests for every operating state | `Application/Placement/*`, `Application/Calendar/*Service.cs`, `Desktop/Services/PlacementServices.cs` |
| B | Rule model, evaluator, precedence, versions; sidecar store; colour freeze; Edit-locations rule UI | `Domain` or `Application/Placement/LocationRules*.cs`, `Infrastructure/Placement/FilePlacementRulesStore.cs`, `PlacementRowViewModels.cs`, `PlacementView.axaml` |
| C ◆ | New picture board + shared table builder + Morning Message width; ten reference renders → **your review** | `Documents/Placement/*`, `AssociateViewModel.cs`, `MorningMessageRenderers.cs` |
| D ◆ | Day view: default, filters, status column, exceptions, preview toggle + preference, Actions menu, no amber | `PlacementViewModel.cs`, `PlacementDayEditor.cs`, `PlacementView.axaml`, new preference store |
| E ◆ | Week view: closed-day hiding, adaptive columns, pinned column/headers, rule statuses, copy-with-rules | same + copy logic |
| F ◆ | Overview: upcoming agenda, searchable history, detail panel; remove Month | same + store search |
| G | Full partitions, clean build, data-compatibility tests (v1 file + no sidecar; rollback), visual references Light/Dark, LOCALTEST `RC16-Phase40C-LOCALTEST`, Windows checklist, spec + architecture updates | docs |

`PlacementViewModel` is already ~1,000 lines; Week, Day and Overview state will be split into their own
view models as part of D–F (internal refactor, same behaviour).

## 6. Risks

- Building on a redesign whose Windows checklist (Phase40b) is still open — Windows issues there would
  surface here too. D1 at least makes it recoverable.
- Pinned headers/column in Avalonia need synchronized scrollers; real-window tests must stay within the
  six run-alone classes and the known headless memory traps (no blank lines / LineBreak in realized text).
- Teams handling of the picture inside Copy Formatted is still unverified on a same-PC Windows install.
- Scope is large (seven milestones); I will stop at each ◆ for your review rather than run through.

## 7. Progress (2026-12-11)

### Implemented

| Milestone | What | Files |
| --- | --- | --- |
| A | `PlacementParkDay` replaces the lossy `PlacementHours`; `PlacementHoursSource` keeps the Calendar's `OperationsCalendarOperatingState` and whether Avenue / North Gate were overridden; Day header says "· Private buyout" / "· Manual hours" and "Hours not published" etc. | `Application/Placement/PlacementParkDay.cs`, `Desktop/Services/PlacementServices.cs`, `PlacementViewModel.cs` (`DayHoursText`) |
| B | Rule model, effective-dated versions, exceptions, evaluator and precedence; sidecar `admissions-placement-rules.json`; colours stored once; Edit locations and operating rules (rule list, weekdays, seasonal ranges with "No last day yet", "Only when the park operates", "Rule changes apply from") | `Application/Placement/PlacementLocationRules.cs`, `Infrastructure/Placement/FilePlacementRulesStore.cs`, `Desktop/ViewModels/PlacementLocationEditorViewModels.cs`, `PlacementViewModel.cs`, `PlacementView.axaml`, `App.axaml.cs` |
| C | One shared `PlacementTableBuilder.Build(date, PlacementParkDay, locations, day, rules)` for Placement and the Morning Message; landscape board renderer; Morning Message embed 760 px | `Documents/Placement/PlacementTable.cs`, `PlacementImageRenderer.cs`, `MorningMessage/MorningMessageRenderers.cs`, `AssociateViewModel.cs`, `PlacementDayEditor.cs` |

| D | Day is the default view; status column with reason and conflicts; row menu (Open / Closed / Follow its rule for this date, Set for a date range…, Clear names); date-range panel listing and removing the location's exceptions; All / Assigned / Unassigned / Closed filters; factual summary; neutral fields and a dash for closed rows; Actions menu (Copy from previous date, Copy week to next week, Show/Hide picture preview, Import, Edit locations and rules); preview hidden by default, shown under the table, remembered in `placement-display.json`; "Edit hours in Passdown…" | `PlacementViewModel.cs`, `PlacementDayEditor.cs`, `PlacementRowViewModels.cs`, `PlacementLocationEditorViewModels.cs`, `PlacementView.axaml`, `MainViewModel.cs`, `App.axaml.cs`, `Application/Placement/PlacementDisplayPreferences.cs`, `Infrastructure/Placement/FilePlacementDisplayPreferenceStore.cs` |

| E | Week hides confirmed closed dates with nothing placed ("Park closed Mon 7 — hidden", Show closed days; buyout / manual / unknown / planned dates never hidden; a fully closed week still shows); shown dates share the width with a 120 px minimum and sideways scrolling; pinned location column and date headers (three scroll viewers kept in step in code-behind, fixed row heights); neutral cells (unfilled tint retired), factual summary; conflict cells tinted, duplicate names outlined; each cell's menu (Open / Closed / Follow its rule for this date, Clear names); both copies through the pure `PlacementCopyPlanner` with a result line naming skipped dates and locations | `PlacementViewModel.cs`, `PlacementDayEditor.cs`, `PlacementView.axaml(.cs)`, `Application/Placement/PlacementCopyPlanner.cs` |

| F | Overview replaces Month: Upcoming (every date of the shown month from today), History (saved dates before today, newest first), one search across every saved date by name, location or date with what matched, a read-only detail card (names, conflicts, closed locations, Breaker / Float) and Open placement → Day; the Month grid, its status chips and `MonthStatus` are removed | new `Desktop/ViewModels/PlacementOverviewViewModel.cs`; `PlacementViewModel.cs`, `PlacementRowViewModels.cs`, `PlacementView.axaml` |

Checkpoint F decisions taken while building (flagged for review):
- Search covers every saved date on the chosen side of today (Upcoming = today on, History = before
  today), not only the shown month; the month arrows still change the unsearched list.
- Upcoming lists every date, including park-closed ones ("Park closed"); History lists only saved dates.
- Upcoming for a past month is empty and points to History.

Checkpoint E decisions taken while building (flagged for review):
- Show closed days is not remembered (it resets each time the week loads).
- Copy from previous onto a confirmed closed date changes nothing and says so (it still replaces the date's
  placement on eligible dates, as before).
- The conflict tint reuses the warning background; empty cells are never tinted.

Checkpoint D decisions taken while building (flagged for review):
- "Closed for this date" keeps using the placement file's per-date Closed flag (as before); "Open for this
  date" is an exception in the rules file, added only when the rule would not already open the location.
- The picture preview sits **under** the table at full width (the board is landscape; beside the table it
  was too small to read and squeezed the name fields).
- A range defaults to the shown date through six days later, status Closed.

### Deviations from the plan

- **No new calendar range method.** The plan proposed `IOperationsCalendarService.LoadParkHoursAsync(from, to)`.
  The existing month read already carries `OperatingState` per day and is cached per month by the section,
  so the interface (and its test fakes) is unchanged. Revisit only if Overview's history needs it.
- **Picture footer:** the Breaker / Float footer appears only when at least one slot has a name (empty
  locations are left out by the same rule). Previously the row was always drawn with "—".
- **Empty placement:** a date with no names at all still cannot be copied ("Add a name first"); only-closures
  dates are treated as empty, as before.
- **Private buyout details text** is not shown in the picture: the details live only in the Passdown draft
  payload and the Calendar read model does not carry them. The header says "Private buyout".

### Reference renders (visual checkpoint C — for owner review)

Synthetic names. Generated by `PlacementTableTests.ReferenceRenders_AllRender` with
`PLACEMENT_REFERENCE_DIR` set; macOS headless QuestPDF/Skia raster, not Windows or Teams evidence.

1. Quiet WinterFest day · 2. Fully staffed summer day (3 columns) · 3. All configured locations ·
4. Additional custom locations with long names · 5. Several people per shift · 6. Several closed locations ·
7. Private buyout · 8. Early Avenue and North Gate openings · 9. All four Breaker / Float slots with long
names · 10. Partial assignments with hours not published.

### Validation (macOS, Release; not Windows validation)

**Milestone G (phase close):** `dotnet clean` then Release build, 0 warnings / 0 errors; full deterministic
partitions **6,760 passed, 0 failed** — Domain 504, Application 1,564, Infrastructure 1,514, Documents 676, UI
mixed 2,229, OperationsCalendarViewTests 35, Phase15ERealWindowLayoutTests 162, RealWindowStartupTimingTests 2,
SpellCheckNavigationLifecycleTests 7, Phase21DMathEditorWindowTests 4, Phase33PreviewWindowTests 63 (+86 over
the 6,674 baseline in §8). New in G: `Phase40CDataCompatibilityTests` (3) — a Phase 40 placement file opens
unchanged with no rules file and is never rewritten by reading; after 40C saves rules and a date the placement
file still has exactly the version-1 shape (`Version`/`Locations`/`Dates`, `Assignments`/`Breakers`,
`LocationId`/`Open`/`Close`/`IsClosed`) and holds no rules; deleting the rules file leaves every placement.
`FilePlacementStore.cs` and `PlacementModels.cs` are byte-identical to `63290e4`, so a rollback build reads the
same file. Repository guards 31 passed.

LOCALTEST package (local only, not a release): `artifacts/local-test/RC16-Phase40C-LOCALTEST/LOCAL-ONLY-RC16-Phase40C-LOCALTEST-win-x64.zip`,
displayed version `0.1.0-rc.16-LOCALTEST.phase40c` (source `<Version>` still `0.1.0-rc.15`, not bumped), SHA-256
`232824a0079edd39eae2399ebc5a0f298833baeff07ef322544f8b263c7f7a7e`, 73.6 MB, 308 files; built from the
uncommitted working tree on `63290e4`; release-content validation and `RealReleaseZip` passed; contains no
placement, rules or preference files; every file under `artifacts/releases/` re-hashed unchanged (42 files).

After Milestone F: clean build 0 warnings / 0 errors; full deterministic partitions **6,757 passed, 0
failed** (UI mixed 2,229; other partitions unchanged). New `Phase40COverviewTests` (5); the three Month tests
were removed with the Month view and the lifecycle test now goes through Overview.

After Milestone E: clean build 0 warnings / 0 errors; full deterministic partitions **6,755 passed, 0
failed** (Domain 504, Application 1,564, Infrastructure 1,511, Documents 676, UI mixed 2,227, plus 35 / 162 /
2 / 7 / 4 / 63). New: `PlacementCopyPlannerTests` (8), `Phase40CWeekViewTests` (7). Week tests in
`PlacementViewModelTests` show closed days (their fake hours close every Monday); the two summary tests were
replaced by factual-count tests; the copy-week test now expects the closed Monday to be skipped.

**Pre-existing test hang (found 2026-12-11, not caused by Phase 40C).** The Phase 40 tests
`PlacementViewModelTests.MorningMessage_CopyPicture_OffWindows_SaysSo_AndNeverTouchesTheDraft` and
`MorningMessage_CopyFormatted_CarriesThePicture_PlainTextDoesNot` deadlock when run alone or first in a fresh
UI test process: the picture render started from the Morning Message never completes and the test thread
blocks. The same render alone in that process takes about 0.2 s, and running the start-up font registration
first does not help. Reproduced on a temporary checkout of `63290e4` (before any 40C change), so it predates this
phase. Inside the full UI partition both pass.

**Resolved (2026-12-11, test-only).** Investigated in a separate session (commit `c73c8b5` on branch
`claude/affectionate-visvesvaraya-06c3da`, from `63290e4`; applied to this working tree at the owner's request,
not merged as a commit). Cause: run alone, the test thread is Avalonia's headless UI thread, so the continuation
after the off-thread render is posted to the dispatcher queue, which the waiting test never drains. The render
itself completes; no effect on the real app was found (its main loop drains the queue and nothing on the Morning
Message path blocks on a task). Fix: `TestSupport/UiThreadPump.RunAsync` runs `Dispatcher.UIThread.RunJobs()`
until the command finishes (30 s limit); the Open, Copy Formatted and Copy Picture calls in those tests use it,
assertions unchanged. Both tests now pass alone (~0.35 s each). Any new test that opens the Morning Message with
the real renderer should use it too.

After Milestone D: clean build 0 warnings / 0 errors; full deterministic partitions **6,740 passed, 0
failed** (Domain 504, Application 1,556, Infrastructure 1,511, Documents 676, UI mixed 2,220, plus the six
run-alone classes 35 / 162 / 2 / 7 / 4 / 63). New: `Phase40CDayViewTests` (13),
`PlacementDisplayPreferenceStoreTests` (4). `PlacementViewModelTests` updated for Day as the default (the
week tests now switch to Week first; `Activate_OpensDayView_OnToday` replaces the Week-default test).

After Milestone C:

Clean build 0 warnings / 0 errors. New tests: `PlacementLocationRuleEvaluatorTests` (25),
`PlacementRulesStoreTests` (7), `Phase40CPlacementRulesTests` (9); `PlacementTableTests` rewritten for the
new contract (16). Full partition results are in the conversation report for this checkpoint.

Specification changes at Milestone C
— §24A.1 (40C in progress, checkpoint), §24A.6 (picture restyle supersedes the deferred-restyle decision;
Morning Message width), §24A.9 (scope), new §24A.10–12 (rules, exceptions, history/storage) and §24A.13
(approved workspace changes, marked implementation pending).

Architecture changes at Milestone C
— `domain-and-application.md` (park day, rules, evaluator, port), `data-and-persistence.md` (rules file,
compatibility and rollback), `pdf-and-printing.md` (shared builder, board renderer, 760 px),
`desktop-ui.md` (hours source, rules store wiring, Edit locations). No dependency-direction change:
Application holds the models and port, Infrastructure the file store, Documents the builder/renderer,
Desktop composes. No SQLite, draft, snapshot or sync change.

## 8. Baseline test table

2026-12-11, macOS, working tree = uncommitted redesign on `3378235`. Release build 0 warnings, 0 errors.

| Partition | Passed | Failed |
| --- | --- | --- |
| Domain | 504 | 0 |
| Application | 1,531 | 0 |
| Infrastructure | 1,500 | 0 |
| Documents | 669 | 0 |
| UI mixed | 2,197 | 0 |
| OperationsCalendarViewTests | 35 | 0 |
| Phase15ERealWindowLayoutTests | 162 | 0 |
| RealWindowStartupTimingTests | 2 | 0 |
| SpellCheckNavigationLifecycleTests | 7 | 0 |
| Phase21DMathEditorWindowTests | 4 | 0 |
| Phase33PreviewWindowTests | 63 | 0 |
| **Total** | **6,674** | **0** |

## 9. Windows checklist (pending — owner)

Use `LOCAL-ONLY-RC16-Phase40C-LOCALTEST-win-x64.zip` on a Windows computer where Teams is signed in **on that
same computer** (the VM strips pasted formatting). Extract it to a new folder and run
`Carowinds.Passdown.Desktop.exe`; About shows `0.1.0-rc.16-LOCALTEST.phase40c`. Your existing placements are
kept: the placement file format did not change, and the new rules file is created beside it on first use.

1. **Opens in Day on today.** The header shows the park hours (or Park closed / why the hours aren't known)
   and Avenue / North Gate times when known. Each location shows a Status in words; empty fields are plain
   (no amber). The summary reads like "7 assigned · 4 closed".
2. **Filters:** All / Assigned / Unassigned / Closed change the list; a row you are typing in stays until you
   change the filter or date.
3. **Row ⋯ menu:** set a location Closed for this date, then Follow its rule; set one Open for a date range,
   check it in the range list, then remove it.
4. **Edit locations and rules** (Actions menu): give Waterpark Gate a season that ended last week. On a date
   after it, Waterpark Gate says "Closed for the season…" and takes no new names. Put a name on it first on
   another date, then close it: the name stays and shows as a conflict ("Has names, but closed — …").
5. **Edit hours in Passdown…** opens Passdown on that date. Set Manual hours or Private buyout there, come back
   to Placement: Day shows "· Manual hours" / "· Private buyout".
6. **Copy Picture** (and Actions → Show picture preview): paste into a Teams chat box (don't send). The board
   is landscape, names readable, closed locations in the Closed list. Turn the preview on, close and reopen the
   app: it is still on.
7. **Week:** park-closed days with nothing planned are hidden and named ("Park closed … — hidden"); Show closed
   days brings them back. Make the window narrow: the grid scrolls sideways while the location column and date
   headers stay put. Type names straight into cells; switch to Passdown and back: saved.
8. **Copy week to next week** and **Copy from previous date**: names are not copied onto closed locations or
   park-closed days, and the message says what was skipped.
9. **Overview:** Upcoming lists this month's dates from today; History lists earlier saved dates. Search a
   name you used, a location and a date (e.g. "Dec 3"); each result says what matched. Select one: the panel
   shows the names; **Open placement** opens it in Day. The Passdown date has not changed.
10. **Morning Message** (Passdown → Actions → Morning Message…) with Include placement picture on: the new
    board shows; Copy Formatted → paste into Teams: the picture appears (or use Copy Picture), and it is
    readable at Teams' width.
11. **Closing mid-edit:** type in Day or Week, close the app at once, reopen: the names are there.
12. Check at 100%, 125% and 150% display scaling, Light and Dark.
13. Optional rollback check: run the earlier `RC16-Phase40b-LOCALTEST` on the same Windows account — your
    placements are all there (rules are simply not used); reopen this build: the rules are back.

Report each item as pass, or what you saw.

## 10. Phase close review (2026-12-11)

Reviewed source baseline: working tree on `feature/admissions-placement` at `63290e4` with uncommitted Phase 40C
changes (plus the unrelated staged `docs/phase38a-github-repository-file-audit.md`, untouched). The
commit hash of this work is not yet known; this record does not invent one.

**Product specification:** Updated — §1 item 12, §22.15 (superseded criteria marked, Phase 40C criteria added),
§24A.1 status, §24A.2 (Day default, Week, Day, Overview; Month retired), §24A.3, §24A.5 (rule-aware copies),
§24A.6 (picture board), §24A.9 (scope), §24A.10–12 (rules, exceptions, history/storage), §24A.13 (implemented).

**Architecture documentation:** Updated — `docs/architecture.md` (data-contract line: rules file and display
preference, placement file still version 1), `domain-and-application.md` (park day, rules, evaluator, copy
planner, display preference port), `data-and-persistence.md` (rules file, compatibility and rollback, display
preference), `pdf-and-printing.md` (shared builder, board renderer, 760 px), `desktop-ui.md` (Day, Week with
synced scrollers in code-behind, Overview view model, Edit hours in Passdown routing). Dependency direction
unchanged: Application holds models, ports and the pure evaluator/planner; Infrastructure the file stores;
Documents the builder and renderer; Desktop composes (`App.axaml.cs` registers the two new stores). No SQLite,
draft, snapshot, sync, retrieval, updater or packaging change; the Month view model types are removed.

**Outstanding limitations:** Windows behaviour, DPI and Teams paste are unverified (§9). The pre-existing
run-alone test hang is fixed (test-only, §7); full partitions after applying it: 6,760 passed, 0 failed. Private
buyout details text is not shown in the picture (§7 deviations). Overview search scans the whole placement
file in memory on each Overview load (small file; not profiled on Windows).
