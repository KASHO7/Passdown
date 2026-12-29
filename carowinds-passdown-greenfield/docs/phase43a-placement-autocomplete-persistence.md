# Phase 43A — Admissions Placement autocomplete and assignment persistence repair

**Status:** implemented and automatically validated on macOS (headless); Windows LOCALTEST package built;
**accepted by the owner on Windows overall (recorded 2026-12-19, §15).** Targets RC.17 (not versioned, not released).
Placement Insights has not started (the owner has since given the number 43B to Morning Message typography).

| Item | Value |
|---|---|
| Authority | Owner brief "Phase 43A — Admissions Placement Autocomplete and Assignment Persistence Repair" (2026-12-18), owner-reported production defect in published `v0.1.0-rc.16` |
| Severity | P1 — operational assignment integrity |
| Starting point | branch `feature/admissions-placement` at `32cbf94` (RC.16 closure record, clean apart from the untracked Phase 38A audit document) |
| Remote `main` (fetched) | `1db8220` — merge of `32cbf94`; tree identical to `32cbf94` (RC.16 acceptance documentation already merged; nothing outstanding) |
| Development branch | `feature/placement-insights`, created from `origin/main` `1db8220` (no upstream; not pushed) |
| Source commits | `6984113` (repair and regression tests), `22aab11` (LOCALTEST identity ordering cases); this record is committed afterwards and changes no source |
| RC.16 | unchanged: tag `v0.1.0-rc.16` → `50b908d`, assets, manifests, signatures and notes untouched; source `<Version>` stays `0.1.0-rc.16` |
| Local Claude files | untouched, still ignored and untracked (no checkout of an older commit or tag was made) |

## 1. Owner-reported defect

Type part of an employee's name in a Placement assignment field, select the full name from the roster suggestion list,
switch to another screen, return to Placement: the full name is gone and only the partially typed text remains. The
owner's screenshot showed full names mixed with partial entries, some on locations marked Assigned. (No real names from
the screenshot are used anywhere in this work; all tests and this record use synthetic names.)

Operational impact: the field, the Day status ("Assigned"), the roster panel, duplicate checks, the placement picture,
Copy Picture and the Morning Message all read the row, so they showed or copied the partial text; the next save of the
same date wrote it to `admissions-placement.json`. At Admissions One a partial entry is not a Supervisor & Above, so the
section additionally held the date ("Correct or clear it to continue").

## 2. Reproduction (deterministic, before the fix)

Real headless window (`PlacementView` over `PlacementViewModel`, synthetic roster), real keyboard text input and real
pointer press/release on the suggestion popup's `ListBoxItem`:

| Scenario | Result before the fix |
|---|---|
| Day, Open/Close: type "Pa", **mouse**-pick "Synthetic Patel", leave Placement and return | field and row reverted to "Pa" (**reproduced**) |
| Same, then another edit on that date and save | "Pa" written to the file |
| Admissions One: type "Pat", mouse-pick a supervisor, leave and return | reverted to "Pat"; the save-on-leave was then held as not allowed |
| Day, **keyboard** pick (arrow + Enter) or arrow + Tab, leave and return | full name kept (not affected) |
| Day Breaker / Float: mouse pick, leave and return | full name kept; but a **roster change** reverted it ("Va") |
| Week cell: mouse pick, leave and return | full name kept (not affected) |
| Next/previous date and back, Day → Week → Day after a mouse pick | first return to Placement or roster change reverted it |

The mouse path is the one the owner described ("select the complete employee name from the dropdown").

## 3. Root cause (confirmed by stack trace and Avalonia 12.1.1 source)

1. Typing updates the box's `Text` (two-way bound to `PlacementRowViewModel.Open`/`Close` or
   `PlacementBreakerViewModel.Name`) and its read-only `SearchText` ("Pa").
2. A **mouse press** on a suggestion selects it in the drop-down `ListBox`; the adapter's `SelectionChanged` sets
   `SelectedItem`, and `OnSelectedItemChanged` writes `TextSelector(SearchText, item)` = the full name into `Text` → the
   row gets the full name (correct so far). The same press moves focus off the text box, so the box closes its drop-down
   *before the release*; the adapter's commit — which, for Enter, silently clears the list's selection — never runs.
   The list keeps the person selected; the box keeps `SearchText = "Pa"`.
3. Leaving Placement saves the full name. Returning runs `ActivateCoreAsync` → `PlacementNameContext.Update` (new
   suggestion lists) → `LoadDayAsync` → `PlacementDayEditor.Load` → `PlacementRowViewModel.Reload` →
   `RefreshNames` → `PropertyChanged(Suggestions)` → the box's `ItemsSource` is replaced (a roster change does the same
   for rows and Breaker / Float).
4. `AutoCompleteBox.OnItemsSourceChanged` → `ClearView` → the `ListBox` loses its selection → the adapter raises
   `SelectionChanged` (not suppressed) → `OnAdapterSelectionChanged` sets `SelectedItem = null` →
   `OnSelectedItemChanged(null)` uses **`text = SearchText`** → `UpdateTextValue("Pa")` → `SetCurrentValue(Text)` → the
   two-way binding writes "Pa" into the row.
5. The row change happened during the editor's load, so it was not marked dirty — but the screen, status, copies and
   Morning Message showed "Pa", and the next edit on that date saved it.

Hypotheses from the brief, as found: (1) selection updating only display text — no; (2) selection not committed — no,
it was committed, then overwritten; (3) TextChanged overwriting — no; (4) focus loss restoring text — no (focus loss
only closed the list early, leaving the stale state); (5) navigation before persistence — no, the save-on-leave saved
the full name; (6) stale debounced save — no; (7) view rebuild restoring an outdated value — **yes, in effect**: the
suggestion-list refresh on reload; (8) async ordering — no; (9) SelectionChanged/TextChanged order — the closing of the
list on press before the release is the precondition; (10) Windows vs Mac event order — the defect is in
cross-platform Avalonia control code; on Windows the popup is a native window, so the press/focus order must be
confirmed by the Windows checklist below.

## 4. Correction

`src/Carowinds.Passdown.Desktop/Controls/PlacementNameBox.cs` (new, presentation only): an `AutoCompleteBox` subclass
with `StyleKeyOverride => typeof(AutoCompleteBox)` (all existing styles, template, filter/selector, Tag commit handler and
automation names apply unchanged). It overrides `GetSelectionAdapterPart` to wrap the built-in adapter in
`ClosedListGuard`, which forwards everything except a `SelectionChanged` that **only removes** the selection while the
**drop-down is closed** — never a user choice. Used by the Day Open/Close and Breaker / Float fields
(`Views/PlacementView.axaml`) and the Week cell editor (`Controls/PlacementNameSlot.cs`).

Event sequence after the fix: steps 1–3 as before; in step 4 the list's selection clear is not passed on, so
`SelectedItem` and `Text` keep the picked name; the row keeps it; any later save writes it. The stale `SearchText` is
harmless: it is replaced the next time the user types or opens the list.

Unchanged: picking, arrowing back to the typed text and Escape while the list is open; typing, replacing and clearing
(text-box path); manual names not on the roster; Admissions One Supervisor & Above rule, Team Lead restriction, roster
activation, duplicate and closed-location behaviour, Assigned/Unassigned meaning (UX-06 remains deferred), Opening /
Closing and Breaker / Float semantics, picture, Morning Message, Day/Week layout, local-only storage, sync. No delay,
sleep, per-keystroke save, view rebuild or new identity field. Assignments store names only; no identity schema added.

## 5. Existing data implications

- Entries saved before the fix may contain partial text where a suggestion was picked with the mouse and the date was
  later saved again. This Mac has no placement file; the owner's records are on Windows and were not read or changed.
- Nothing is repaired automatically: no initials expanded, no fuzzy matching, no deletion, no history rewrite.
- To correct: in Placement, open each affected date and re-pick the intended person. Likely candidates are short entries
  that are not roster names. Past dates are edited the same way.
- Side effect to know: Placement suggests "names used before" from saved history (non-Admissions One fields), so a saved
  partial such as "Pa" can appear as a suggestion until no saved date contains it. Not changed in this repair.
- **For Phase 43B (Placement Insights):** history before this fix can hold partial, non-roster strings; analytics must
  not treat them as people or silently merge them into roster members. Reconciliation (if any) needs an owner decision.

## 6. Downstream consistency

*Correction (Phase 43B, 2026-12-19): this section was headed "verified". Phase 43A's new tests checked the Day field and
row, the stored data, the editor's day after a return and a restart; the other consumers were reasoned from shared code
and their existing tests. The Morning Message picture after a mouse pick is now tested directly
(`Phase43B_MousePick_TheMorningMessagePictureHasTheFullName`). Placement's own
Copy Picture is tested since Phase 43B2 (`Phase43B2_MousePick_CopyPictureHasTheFullName`).*

All consumers read the row/editor, so they now receive the committed name: Day fields and status, Week grid, Overview
(from saved files), roster panel, duplicate checks, closed-location conflict ("Closed · assigned" — Phase 42A tests pass
unchanged), placement picture and Copy Picture (`PlacementDayEditor.Table`), Morning Message (placement from the
saved store). The test `Phase43A_RestrictionsCopiesAndRestart_UseThePickedNames` checks the editor's day after a return
and a restart from the same files.

## 7. Regression tests (12 new, `Phase15ERealWindowLayoutTests.Phase43APlacement.cs`, run-alone class)

Real window, real text input, real pointer press/release on the popup item, real key presses:

- `Phase43A_MousePick_SurvivesLeavingAndReturning_AndTheNextSave` ×5 (Open, Close, Admissions One, Breaker AM 1,
  Breaker PM 2; similar prefixes "Pat…"/"Va…"); also asserts every Day name field is a `PlacementNameBox`.
- `Phase43A_KeyboardPick_EnterOrTab_SurvivesLeavingAndReturning` ×2.
- `Phase43A_MousePick_SurvivesDateDayWeekAndRosterChanges` (next/previous date, Day → Week → Day, a roster change
  with a Breaker / Float pick, leave/return).
- `Phase43A_ReplaceClearAndManualEntry_StillWork`, `Phase43A_RapidPicksAcrossFields_EachKeepsItsName`,
  `Phase43A_RestrictionsCopiesAndRestart_UseThePickedNames` (Admissions One offers no Team Lead; shutdown flush and a
  new section over the same files), `Phase43A_WeekCellMousePick_SurvivesLeavingAndReturning`.

Without the fix 8 of 12 fail (the Breaker / Float roster-change step was also confirmed to fail alone); with it all pass.
The remaining 4 passed before (keyboard and Breaker-on-return paths, which were not affected) and stay as guards.
Domain: 4 version-ordering cases for `0.1.0-rc.17-LOCALTEST.phase43a1` (sorts above RC.16 and RC.17; not an RC-channel
version; RC.16 never offered over it). Stale pending saves: the test view model's save delay completes at once, and
every scenario checks the stored value after flush.

## 8. Performance (same Mac, headless Skia, `PerfBenchmarks placement <scratch> 30`; not Windows evidence)

| Seven-day operation, median | Before | After |
|---|---|---|
| Cold activation (Day) | 184.0 ms | 194.8 ms |
| Day next / previous | 11.0 ms | 11.7 ms |
| Week next / previous | 31.0 ms | 35.9 ms |
| Week cell typing + save | 1.83 ms | 1.92 ms |
| Week → Day / Day → Week | 109.8 / 118.6 ms | 102.1 / 122.5 ms |
| Returning to Placement | 3.77 ms | 3.34 ms |
| Soak (900 cycles) heap / visuals | 104.6 → 114.0 MB / 2035 → 2035 | 111.9 → 101.1 MB / 2035 → 2035 |

Mon–Tue-closed fixture: all medians within ±15 % in both directions. Differences are within run-to-run noise; the change
adds one small wrapper object per realized name box and no timers, saves, I/O or network.

## 9. Full validation (macOS, Release, `Category!=LiveSmoke`)

| Partition | Result |
|---|---|
| Domain / Application / Infrastructure / Documents | 517 / 1,608 / 1,558 / 715 passed |
| Ui.Tests mixed partition | 2,348 passed |
| Run-alone classes | OperationsCalendarViewTests 35, Phase15ERealWindowLayoutTests 183, RealWindowStartupTimingTests 2, SpellCheckNavigationLifecycleTests 7, Phase21DMathEditorWindowTests 4, Phase33PreviewWindowTests 63 |
| **Total** | **7,040 passed, 0 failed, 0 skipped** (RC.16 close 7,024 + 12 + 4; nothing removed, skipped or weakened) |
| Repository guards | 31 passed |
| Clean Release build (`--no-incremental`) | 0 warnings, 0 errors |

Memory watchdog (testhost > 3 GB) never fired. Live official-site tests were not run. (The brief's "7,015" is the
pre-RC.16-preparation baseline; RC.16 closed at 7,024 — [RC.16 record](releases/rc16-release-preparation.md) §9.)

## 10. Windows LOCALTEST package

| Item | Value |
|---|---|
| Label | `RC17-Phase43A1-LOCALTEST` (new folder; every earlier package untouched) |
| Built from | `22aab11`, working tree clean apart from the untracked Phase 38A audit document (not packaged) |
| Version shown in the app (About) | `0.1.0-rc.17-LOCALTEST.phase43a1` (informational `0.1.0-rc.17-LOCALTEST.phase43a1+22aab11a50a1166400f9f391423f4904e25fd982`) |
| ZIP | `artifacts/local-test/RC17-Phase43A1-LOCALTEST/LOCAL-ONLY-RC17-Phase43A1-LOCALTEST-win-x64.zip` |
| SHA-256 | `99fec7edc66902942319ec35dafdef061b1b02b0e8d0a8f04f260a6f2547bbcb` |
| Size | 77,431,423 bytes (73.8 MB), 308 files (164.8 MB uncompressed) |
| Command | `pwsh` 7.6.10: `Build-PortableRelease.ps1 -LocalTestLabel RC17-Phase43A1-LOCALTEST -LocalTestVersion 0.1.0-rc.17-LOCALTEST.phase43a1` |

Checks: the script's release-content validation passed for the staging folder and the ZIP (308 files). With
`CAROWINDS_RELEASE_ZIP` set to this ZIP, `RealReleaseZip` and the repository guards: 32 passed. The ZIP lists no
database, WAL/SHM, draft, sync file, roster/placement data, key, certificate, credential, Claude, test or harness file.
The sorted SHA-256 listing of all 9,124 files under `artifacts/releases` and `artifacts/local-test`, excluding the new
folder, is identical before and after. Unsigned, local-only, not a release.

Identity: a LOCALTEST identity sorts above its release and is not an RC-channel version, so this build is never offered
RC.16 and is not itself offered as an update (same as every earlier LOCALTEST; Domain tests above). Use the disposable
`CarowindsTest` account; a later genuine updater test must start from a real published release.

## 11. Owner Windows acceptance checklist

Extract the ZIP to a new folder on the disposable test account and run `Carowinds.Passdown.Desktop.exe`; About should
show `0.1.0-rc.17-LOCALTEST.phase43a1`. Use synthetic roster names (Settings → Admissions Roster), e.g. "Test Patel",
"Test Patton" (Supervisor & Above) and "Test Vance", "Test Valdez" (Team Lead).

1. Placement → Day. In an **Opening** field type "Pa"; click **Test Patel** in the list with the mouse.
2. Immediately click another sidebar section (e.g. Dashboard).
3. Return to Placement: the field still shows **Test Patel** (not "Pa").
4. Repeat 1–3 in a **Closing** field.
5. Repeat using the keyboard: type "Pa", arrow down, Enter; then also arrow down + Tab.
6. Repeat in a **Breaker / Float** field; then edit the roster in Settings (add a person) and return — still the full name.
7. Pick a name, then switch at once Day → Week → Day: full name in both views.
8. Pick a name, step to the next date and back: full name.
9. Pick names, close the app normally, start it again: full names.
10. Copy Picture and the Morning Message show the full names.
11. Admissions One still suggests only Supervisor & Above, and a Team Lead typed there is still refused when you leave the field.
12. A name typed without the list (not on the roster) is kept; replacing a picked name and clearing a field still work.
13. Note any old partial entries you find on real dates — they are not changed automatically; re-pick the person to correct them.

Report "works" or the step that differs. Headless results above are not Windows evidence.

## 12. Product specification and architecture review

- **Product specification:** Updated — §24A (Phase 40D "Typing names") gains one sentence: a name chosen from the
  suggestions with mouse or keyboard is the field's entry and is never replaced by the typed text; still editable.
  Authority: this owner brief (corrects a defect; no new rule).
- **Architecture documentation:** Updated — `docs/architecture.md` (Phase 43A summary; corrected a stale "Source
  `<Version>` is `0.1.0-rc.15`" to the verified `0.1.0-rc.16`) and `docs/architecture/desktop-ui.md` (PlacementNameBox,
  guard and mechanism). Reviewed — no change: dependencies, DI, state ownership, persistence formats (placement file
  v1, schema 18, sync envelope 1, draft 4, snapshot 2), retrieval, PDF, lifecycle, threading, configuration, security,
  packaging.

## 13. Remaining limitations

- Windows acceptance pending; headless pointer input approximates the Windows native popup.
- The popup still closes on the mouse press (Avalonia behaviour); the pick is applied on the press as before.
- Saved partial entries from before the fix remain until corrected by hand and can be suggested as "names used before".
- Week cells and keyboard picks were never affected; the guard is applied there for consistency only.

## 14. Deferred

Placement Insights (43B), identity storage, history reconciliation or migration, analytics, staffing suggestions,
remaining Phase 42 UX items (including UX-06) — not started. Phase 43B begins only after Phase 43A Windows acceptance.

## 15. Owner Windows acceptance

The product owner tested the Windows LOCALTEST build and confirmed: "it works" (recorded 2026-12-19 from the Phase 43B
brief). This is overall acceptance; no individual step of §11 was reported separately.
