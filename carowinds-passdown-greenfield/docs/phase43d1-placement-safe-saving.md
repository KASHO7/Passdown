# Phase 43D1 — Admissions Placement safe saving

Status: **accepted by the owner on Windows, 2026-12-19 ("it works", overall; §20.1).** Targets RC.17. Branch
`feature/placement-insights`, starting HEAD `5644c2d`. **Nothing is synchronized between computers yet.**

## 1. Owner authorization

2026-12-19 (Phase 43D1 brief): all nine Phase 43C recommendations approved, with explicit decisions recorded in
[Phase 43C](phase43c-placement-personal-sync-architecture.md) §18.1. This phase is limited to safe local saving.

## 2. Result in short

- A save now contains **only the fields that were changed**, each with the value it started from. It is applied to the date as it is
  saved at that moment.
- A change to one field can no longer undo another field, restore a cleared name, or remove a name the screen does not show.
- If the same field was changed elsewhere in the meantime, nothing is overwritten. The user chooses.
- Three other ways to lose an entry were found, reproduced and fixed (§4.2).
- File formats, existing records and normal use are unchanged.

## 3. Save paths before this phase

| Path | Meant to change | Wrote | Stale state could overwrite |
|---|---|---|---|
| Day Opening, Closing, Breaker / Float (typed, picked, replaced, cleared) | One field | **The whole date, from the rows on screen** | Yes |
| Week cells | One field | The whole date (same editor) | Yes |
| Clear names | Open and Close | The whole date | Yes |
| Closed for this date | Closed choice; date exceptions removed from the rules | The whole date; the whole rules file | Yes (date) |
| Open for this date, Follow rule | Closed choice; exceptions | The same two files | Yes (date) |
| Copy from previous date | The whole date, on purpose | The whole date | Yes |
| Copy week, Excel import | Dates with nothing placed | Those dates, checked inside the write | No, already safe |
| Date, view and section change, Copy Picture, closing the app | Whatever is pending | The same save | Yes |
| Roster change | Nothing in the placement | Nothing (Phase 43A guard) | No |
| Edit locations | Location list | Location list only; dates kept | Not for dates |
| Operating rules, colours, date ranges | Rules | The whole rules file from memory | Not for dates; see §15 |
| Roster in Settings | Roster | The whole roster from one shared copy | Not for dates; see §15 |

All date changes already went through one method in `PlacementViewModel` and one store. No path bypassed them.

## 4. Reproduced failures

Tests were written first and run against the unchanged code, with the real file store and two screens open on the same date.
**All 19 cases failed.**

### 4.1 Stale screen (14 cases)

| Case | Before |
|---|---|
| Ten pairs of unrelated fields: Opening and Closing, two locations, assignment and Breaker / Float, two Breaker / Float slots, assignment and closure, closure and assignment, clearing beside another change, Day and Week | The first change was undone. A cleared name came back. |
| Same field, three variants | The later, stale value replaced the newer one with no message |
| A name saved at a location the screen does not list | Erased by any other edit on that date |

### 4.2 Other lost entries (5 cases)

| Case | Before |
|---|---|
| Changing the date while a save is still being written, and that save fails | The date changed as if it had been saved |
| Typing while the next date or Week is still loading (2 cases) | The entry was discarded |
| A failed save when leaving Placement | The entry was replaced on return |
| Copy Picture after a failed save | Said only "copied" |

**How likely were these?** The stale-screen cases need a second writer. One copy of the app has one Placement screen, so this was not
an everyday fault; it would have become one with synchronization. The cases in 4.2 need a slow or failing disk, or very quick typing. None was
reported by the owner.

## 5. Root cause

The store offered only "save this whole date". The screen therefore had to send everything it showed, including fields nobody
touched and copies that were out of date. The store's lock covered its own read and write, but the stale value was already inside
the request. Separately, the screen did not wait for a save already running, and reloading replaced unsaved entries.

## 6. Implementation

| Part | Change |
|---|---|
| `PlacementDayEdit` (Application, new, no I/O) | The changed fields: field, value it started from, new value. Applies itself to a saved date and reports the outcome |
| `PlacementDay` | Read one field; change given fields only |
| `IPlacementStore.ApplyEditAsync` | Replaces `SaveDayAsync`. **There is no longer a way to save a whole date from a screen** |
| `FilePlacementStore` | Read, compare, change and write in one locked step. Reads take the same turn |
| `PlacementDayEditor` | Remembers the date as read; works out the changed fields; takes in the result |
| `PlacementViewModel` | One save at a time; waits for a running save; keeps unsaved entries; the two conflict choices |
| `PlacementView` | **Keep My Entry** and **Use Saved Value**, shown only during a conflict |
| `release-content-rules.json` | Placement, rules, roster and display files are forbidden in packages |

No new dependency, registration, setting, file or background task. The half-second pause before saving is unchanged.

### 6.1 Outcomes

| Outcome | Meaning |
|---|---|
| Applied | The changes were written |
| Already applied | The saved values are already the intended ones; nothing is written |
| Conflict | A field was no longer what the edit started from. It is left as saved; other independent fields in the same save are written |
| Exception | Storage failure; nothing was written |

## 7. Same-field conflicts

The screen keeps the entry and says, for example: *"Guest Services (1230) Open on Thu 10 was changed to Synthetic Patel after you opened
it. Your entry, Synthetic Vance, isn't saved yet."*

- **Keep My Entry** saves the entry over the value just shown. If the value changed yet again, it asks again.
- **Use Saved Value** shows the saved value. Other unsaved entries are still saved.
- Until one is chosen, the date and view do not change, like an entry held by the Admissions One rule. Leaving the section and returning keeps
  it. **Closing the application drops the undecided entry**; the saved value stays.

No clock is used. Comparing the starting value cannot notice a field that was changed and then changed back; the result is the same as
if it had not been touched. The Phase 43C versions will distinguish that between computers.

## 8. Clearing

Empty text in an edit is an intentional clear. A field not being changed is simply absent from the edit. A stale screen cannot
restore a cleared name, and a new name can be entered afterwards. A date with nothing left is removed from the file, as before. The
version 1 file still cannot say "cleared" apart from "never entered"; that record comes with synchronization (Phase 43C §7.2). No
tombstones were added.

## 9. Compound actions, closure and rules

- **Copy from previous date** is all or nothing. If any field of the date changed meanwhile, none of it is saved until the user
  decides; Use Saved Value drops the whole copy.
- **Clear names** sends both fields in one write.
- **Closed for this date** changes only the Closed choice. Names stay, and reopening shows them again.
- Open, Close and Follow rule also change the rules file. Two files cannot be written as one step. The rules are saved first; if
  the date's save then fails, the choice stays on screen as unsaved and is retried.
- Rule meaning, `Closed · assigned`, Admissions One and unassigned counts are unchanged.

## 10. Atomicity and concurrency

| Guarantee | Basis |
|---|---|
| Overlapping saves in one running app cannot lose each other's fields | One lock covers read, compare, change and write; 26 overlapping edits tested |
| Overlapping edits of one field have one winner; the others are told | 12 overlapping edits tested |
| Import or Copy week overlapping an edit never mixes them | Tested |
| A reader never sees a partial file | Existing atomic writer: temporary file, flush to disk, rename |
| A read in this app cannot have the file open during the rename, which Windows refuses | Reads share the lock |
| An unreadable file is never replaced | As before |

**Not guaranteed:** two copies of the app running at once on one computer. Stale values are still detected, but two saves within the
same few milliseconds could overlap. The app does not prevent a second copy, and this is unchanged. Nothing is claimed between computers.

## 11. Failure and retry

A failed save keeps the entries, shows "Couldn't save the placement on this computer. Your entries are still here." and keeps the
date on screen. The next edit, navigation or return to Placement tries again, with only the changed fields, so newer unrelated
changes survive. There are no timed retries. The message clears once the save works. Copy Picture reports an unsaved
entry along with "copied".

If the app is closed while saving still fails, the entry is lost, as before.

## 12. Compatibility

Verified in source: SQLite schema 18; Personal Sync envelope 1; draft 4; finalized snapshot 2; Placement, rules and roster files 1. None changed.

A version 1 file with partial names, an unlisted location and other dates was edited in a test: exactly one value changed. Nothing is
repaired, migrated or rewritten at startup. RC.16 reads the files as before. A location that gets its first name
on a date may be listed last in the file instead of in screen order; nothing depends on that order.

## 13. Phase 43A protection

`PlacementNameBox` is unchanged and all Phase 43A real-window tests pass. Only the field's value is compared and saved; suggestion
lists never reach the store. New tests pick a name by mouse and keyboard on a stale screen, change date, leave and return: the full
name is stored beside the other change. Values that arrive after a save are placed only in fields the user has not touched.

## 14. Boundary for synchronization (later phases)

- Received changes will enter through the same store step and lock as local edits, as field changes that name the value they
  replace. A date never has to be saved or rebuilt from the screen.
- Unrelated fields are kept by construction. A conflict already returns both values, which is what the review screen needs.
- `PlacementDayEditor.Accept` already refreshes untouched fields and leaves typed ones alone. A later phase must call it when data arrives, not
  only after a save, and must also protect a focused field or open suggestion list that has no typed text yet.
- The store lock serializes local and received changes within the app.

Nothing for synchronization itself was added: no folder, publisher, schedule, watcher, setting or state file.

## 15. Deviations from the approved plan

Phase 43C §17 also listed narrow saves for **roster, locations and rules** (H2), **strict reads** (H3) and **unique ids** for new
custom locations in 43D1. The 43D1 brief limits this phase to assignments and asks not to rewrite the other stores, so these move to the **start of
43D2** and must be finished before anything is received. Today each of those files has a single writer, so no loss was found.

Phase 43C §9.2 lets a new typed value settle a conflict. Here the entry stays held until a button is used, because saving happens while typing and
could otherwise settle it by accident.

## 16. Automated tests

| Area | Tests |
|---|---|
| Edit rules (Application) | 8 new |
| Real file: overlap, failure, retry, repetition, version 1 compatibility; package exclusion | 10 new |
| Two screens, navigation, failure, conflict choices, copy, closure, Admissions One, picture, Overview, roster status | 31 new (19 of them failed before the fix) |
| Real window: mouse and keyboard picks on a stale screen; conflict buttons | 3 new |

**Copy Picture.** The gap reported in Phase 43A was closed in 43B2 (pick, leave, return, copy). This phase adds a test that runs
Placement's own Copy Picture with the real picture renderer after a merged save, and checks the names given to it and the PNG passed to the
clipboard step. The Windows clipboard itself is not automated; it is on the checklist.

Final totals: §18.

## 17. Performance

macOS development computer, Release build, synthetic data, median. **Not Windows evidence.** "Before" is commit `5644c2d`.

| Save to a real file (1 field) | Before | After |
|---|---|---|
| 1 quiet date | 3.0 ms | 3.0 ms |
| 1 busy date | 3.0 ms | 3.0 ms |
| 4 weeks | 2.5–3.9 ms | 4.0–4.3 ms |
| Season of 200 dates (386 KB) | 5.0–5.6 ms | 5.0–5.8 ms |
| 1,000 dates (1.9 MB) | 13.1 ms | 13.0–13.9 ms |

Saving six fields at once costs the same as one. Each figure is the median of 50 saves; ranges are two runs. Differences are within run-to-run variation.

| Screen (seven open days) | Before | After |
|---|---|---|
| Next / previous date | 11.9 ms | 10.1 ms |
| Next / previous week | 37.7 ms | 32.9 ms |
| Week → Day | 101.9 ms | 92.4 ms |
| Day → Week | 123.8 ms | 115.1 ms |
| Type in a Week cell and save | 2.1 ms | 1.8 ms |
| Return to Placement | 3.0 ms | 3.0 ms |

These are unchanged, not faster. The grid is not rebuilt after a save, and no history is read again. Suggestion lists and the picture renderer
were not changed, so they were not measured separately.

Memory: two soaks of 7,200 operations each ended at 114.1 and 101.4 MB (from 107.5 and 108.4 MB); before, 101.2 MB (from 111.6 MB). No steady growth, and
the number of controls on screen did not change.

## 18. Validation

| Partition | Passed |
|---|---|
| Domain / Application / Infrastructure / Documents | 517 / 1,616 / 1,568 / 730 |
| UI, shared run | 2,382 |
| Run-alone window classes: Operations Calendar / Phase 15E / Startup timing / Spell check / Math editor / Preview | 35 / 190 / 2 / 7 / 4 / 63 |
| **Total** | **7,114 passed, 0 failed, 0 skipped** (7,062 + 52 new) |

Repository guards 31 of 31. Full Release rebuild: 0 warnings, 0 errors. Live website tests were not run. No existing assertion was removed;
tests that prepared data with `SaveDayAsync` now do so through the new edit.

Two earlier runs are not counted. One was started with the wrong shell, which mixed the run-alone classes into the shared run. In the
other, the new conflict-button test failed because an earlier test in its class had left the application without a theme; the test now sets its own.

## 19. Windows LOCALTEST package

| Item | Value |
|---|---|
| Label | `RC17-Phase43D1-LOCALTEST` (new folder; includes Phases 43A, 43B and 43B2) |
| Built from | `df6fc98` (same source as `585634f`), clean apart from the untracked Phase 38A audit document (not packaged) |
| Version shown in About | `0.1.0-rc.17-LOCALTEST.phase43d1` (read back from the packaged binary) |
| ZIP | `artifacts/local-test/RC17-Phase43D1-LOCALTEST/LOCAL-ONLY-RC17-Phase43D1-LOCALTEST-win-x64.zip` |
| SHA-256 | `b84158f9295c51799d5001017cdaf837707c6f503e7cc36a531e6649b593adfb` |
| Size | 77,479,040 bytes (73.9 MB), 308 files (164.9 MB uncompressed) |

Release-content validation passed for the folder and the ZIP, now also forbidding Placement and roster files. `RealReleaseZip` plus the
guards: 32 passed. The file list is the same 308 names as the accepted 43B2 package: no employee, placement, database, draft or sync
data, credential, key, Claude file or test tool. All 15,715 earlier artifact files are hash-identical. Unsigned, local-only, not a release.

## 20. Windows acceptance checklist

Use the disposable Windows account and made-up names. **This version does not share anything between computers.**

1. Enter several Opening and Closing names.
2. Pick names from the suggestion list and switch to another section immediately.
3. Return: the full names are still there.
4. Change one name: the others stay the same.
5. Clear one name: the others stay the same.
6. Fill and change Breaker / Float fields.
7. Switch between Day and Week: the names match.
8. Go to another date and back.
9. Set a staffed location to Closed for this date, then Follow its rule: the names are still there.
10. Admissions One still refuses a Team Lead.
11. Close the app right after typing a name, then open it again: the name is there.
12. Overview shows the same names.
13. Copy Picture in Placement: paste it and check the full names.
14. Morning Message: the picture and the formatting are as accepted.
15. Typing and moving between dates feel as quick as before.

Stale screens, overlapping saves and failed saves are covered by automated tests. Please do not edit the Placement files by hand. The
two conflict buttons should **not** appear in normal use; if they do, note what you were doing.

### 20.1 Owner result (added 2026-12-19)

The owner completed this checklist with `RC17-Phase43D1-LOCALTEST` and confirmed **"it works"**. This is an overall acceptance. No item-by-item, Narrator,
scaling or performance results were reported.

## 21. Limitations

Added later: the first three points below are closed by [Phase 43D2A](phase43d2a-placement-storage-safety.md), which awaits its own Windows acceptance.


- Two running copies of the app: §10.
- An undecided or unsaved entry is lost when the app closes: §7, §11.
- Roster, location and rule saves are still whole-file: §15.
- Windows behaviour, speed and Narrator are not verified until the owner's check.

## 22. Remaining phases

- **43D2** (roster, location and rule saves; strict reads; ids; merge engine and files), **43D3** (first sync, backups, conflicts), **43D4**
  (settings, live refresh, closing publish), **43E** (two-computer Windows acceptance). None is started.
- **Separate, blocks RC.17 publication:** repair of the existing draft, note and Early Ride Time lost edit, 43S1–43S3 (Phase 43C §18.2). Not changed here.

## 23. Product specification review

**Product specification:** Updated — `AGENT_BUILD_SPEC.md` §24A.8 (field-level saving, conflict choices) and §24A.9 (Placement Sync approved, not implemented), under the authorization in §1.

## 24. Architecture documentation review

**Architecture documentation:** Updated — `docs/architecture.md`, `docs/architecture/data-and-persistence.md`, `docs/architecture/desktop-ui.md` and `docs/architecture/personal-sync.md`. Dependencies, registrations, schemas, formats, retrieval, Personal Sync and PDF output are unchanged.
