# Phase 43D3 — Initial Placement synchronization and conflict resolution

Status: **implemented and validated on the development computer; awaiting owner validation.** Targets RC.17. Branch `feature/placement-insights`, starting HEAD `e8b491c`.
**Nothing in the app can open these screens or synchronize Placement.** Phase 43D2B1 is still not accepted on Windows.

> **Corrected by [Phase 43D3A](phase43d3a-placement-architecture-conformance-corrections.md) (2026-12-20).** A conformance review found points in this phase that did not match the approved design or were described wrongly. They are marked below; the rest of this record is as written at the time.

## 1. Owner authorization

2026-12-20, the owner: *"I am away from my computer atm, let's get started on the next phase and I will test later."*

This authorizes **developing** Phase 43D3 before the Phase 43D2B1 Windows run. It accepts no Windows test. The authorization is conditional: if the run shows an engine defect, that comes first.

## 2. Outstanding Windows acceptance

| Phase | State |
|---|---|
| 43D2A | Accepted on Windows, 20 of 20 |
| 43D2B | Not accepted: the engine check failed 8 of 9, twice |
| 43D2B1 | Corrected; Mac checks pass. **x64 engine, Arm64 engine and ordinary app: all not yet run on Windows** |
| 43D3 | Not yet run on Windows |

The files for those runs are unchanged (compared by SHA-256 before and after this phase):

| File under `artifacts/` | SHA-256 |
|---|---|
| `placement-sync-check/RC17-Phase43D2B1/Carowinds.PlacementSyncCheck.exe` (x64) | `e0eb1cb463635bfbbd950e4d69b6754d62363ccbed8611c218811177f42df15a` |
| `placement-sync-check/RC17-Phase43D2B1/arm64/Carowinds.PlacementSyncCheck.exe` | `1160fc2341c661c8be69faf3cee25d0dae51d024727f1b5e0c18e6f6c088da88` |
| `local-test/RC17-Phase43D2B1-LOCALTEST/…-win-x64.zip` | `f2cb5d1363f782eb9d11ec9686614610f95c0021d0a19cfec1e8e06cddec0ed8` |

The replace step they test (`SharedFileReplace`) was not touched. The engine around it got the additions in §4, so the 43D2B1 programs do not cover Phase 43D3 (Gate C does).

## 3. Baseline

7,316 tests and 31 repository guards passed at `6879b43`. RC.16 is unchanged: its tag points to `50b908d`.

## 4. What was built

The approved design ([Phase 43C](phase43c-placement-personal-sync-architecture.md) §8, §9, §13). *Corrected 2026-12-20: not "without change", as this record first said; see the note above.*

| Part | Where |
|---|---|
| Contract `IPlacementSyncWorkflow`, preview, labels, results | `Application/Placement/Sync/PlacementSyncWorkflow.cs` |
| Workflow: look, compare, confirm, finish, review, decide, restore | `Infrastructure/Placement/PlacementSyncWorkflow.cs` |
| Recognizing the folder | `Infrastructure/Placement/PlacementSyncDestinations.cs` |
| Backups | `Infrastructure/Placement/FilePlacementBackupStore.cs` |
| Words, view models, views | `PlacementSyncPresentation`, `PlacementSyncViewModel`, `PlacementSyncReviewViewModel`, `PlacementSyncView`, `PlacementSyncReviewView` in Desktop |

Engine additions: what was confirmed is kept in this computer's own state; every later pass checks the folder first; the confirmed comparison is checked again inside the first pass; several answers can be recorded in one pass. The published files and the three Placement files keep their formats. This computer's state file has two more optional entries and the same version; only the unreleased engine reads it.

## 5. Recognizing the sync folder

The identity is the one Personal Sync already writes once in its manifest (`SyncSpaceId`). Placement only reads it. In a folder without one, it is created by Personal Sync's own step, after the user confirms. There is no new shared file that computers overwrite.

| Found | Result |
|---|---|
| Same place, same identity | Confirmed; goes on |
| Same identity, other place, the old place is gone, this computer's own files are in it | Moved; goes on. *Corrected in 43D3A: an old place that merely couldn't be opened also counted as gone; that now needs confirming* |
| Same identity, other place, and the old one is still there | A copy; compare and confirm |
| Other identity, but this computer's own files are in it at the same place | Two computers created it at the same time; goes on |
| Other identity | Different; compare and confirm. The earlier folder is left alone |
| Same place, the identity or all Placement files gone | Reset; compare and confirm |
| Only some Placement files gone | Same folder; this computer publishes its files again |
| Can't be opened | Unavailable. Never treated as empty, never created |
| Identity damaged / from a newer version | Stops; left as it is |

A new confirmation of a computer that was already joined gives it a new reference. What differs then is a conflict; nothing older can win silently.

## 6. The comparison

It shows what each side has (dates, people, locations, date range), what is already the same, what would be added on each side, the conflicts, and, if there are any: files that couldn't be used, entries not saved yet, entries waiting for a location, entries that can't be shared. "Show details" lists the additions, up to 200 per side; the counts are always complete.

It changes nothing anywhere. No side is the master. Names for blank places on existing dates are counted separately, because older data can't say whether a blank was cleared on purpose.

## 7. Confirming, and what happens if something changed

**Confirm and synchronize** compares again before the backup, and once more inside the first pass, before anything is saved. If a local value, a file in the folder, or the folder's identity differs from what was shown, nothing is combined. The new comparison is shown with the reason, and it must be confirmed again. Choices already made are kept only where the conflict and all its values are the same.

Tested: a change on either side before confirming, just before the backup, and just after it; another folder; another identity; confirming twice.

## 8. Backup

- Made before the first synchronization, before using another folder, and before a restore.
- Holds the placements, operating rules, roster, unsaved entries and this computer's sync record. All three data files are copied while their writer locks are held, so they belong together.
- Written to `placement-backups/` in local app data; its manifest with a hash of every file comes last. It is then read back as strictly as the app reads the originals. Without a valid backup nothing is combined.
- A backup whose confirmation was refused is removed, so that it doesn't push out a useful one.
- Backups contain employee names. They are never published, logged or packaged.

**Retention.** The five newest usable backups of this Windows user on this computer. Order is by number, not by the clock. Older ones go only after the new one is validated. Backups needed by an unfinished step are kept in addition. A damaged one doesn't count and isn't deleted (43D3A: the newest damaged one is kept). An incomplete one is cleared away at the next backup.

## 9. Interruption

The confirmation is saved before the first local change. From then on the first synchronization is either finished or known to be unfinished, and **Finish synchronizing** continues it. Nothing is added twice.

| Stopped | Afterwards |
|---|---|
| Before the confirmation was saved | Nothing changed; start again |
| After it, at any later step | Unfinished; the next pass completes it |

Tested with a stop at twelve steps: around the backup, after joining, after the number and the records, after locations, rules, roster and dates, before, between and after publishing. Also with a published file in use. The several local files are **not** replaced in one atomic step; the order of steps and the records make a half-done state recoverable.

## 10. Restore

1. What is there now is backed up first, even if a file is damaged.
2. Synchronization is turned off on this computer.
3. The three files are put back, each only if it is still as it was when backed up. Something saved in between is not overwritten: the user is told and can start the restore again, which backs it up first.

The sync folder and the files of other computers are not touched. Old sync metadata is never put back. Synchronizing again needs a new comparison, and a restored older value is then a conflict with the newer one. Blank places are filled from the folder, as in any first synchronization. Unsaved entries stay. An interrupted restore blocks everything else until it is finished.

## 11. Reviewing conflicts

One conflict at a time, in a list with its state in words (Open, Later, Chosen, Settled). Each shows location, date, field and every value with whose it is.

| Conflict | Answers |
|---|---|
| A name, or a name and a cleared place | Each value. A cleared one reads "No name (cleared)" / "Keep it cleared" |
| Closed on one computer, names on another | Keep it closed / Keep the names / Keep both |
| Roster name, role or status; location name or visibility | Each value |
| Operating rule | Each rule; only the entries that differ |
| One date or range opened or closed | Each choice |
| One roster name, two entries | One person / different people, with a new name for one |

- Nothing is preselected. There is no answer for all and no "keep everything from this computer".
- With several computers: "Computer 2", "Computer 3"; after a restore also "This computer, before".
- **Review later**, or closing, leaves a conflict open. It is still there after a restart, and each computer keeps its own value.
- In the first comparison, choices are kept and recorded when it is confirmed. Afterwards each is recorded at once.
- If the values changed meanwhile, the choice is refused and the current values are shown.
- A filter appears only when there is more than one kind.

## 12. Same names

*Replaced by [Phase 43D3A](phase43d3a-placement-architecture-conformance-corrections.md) §1, §4 and §5. As built in this phase:*

- **People.** Compared as the roster does (case and spaces); similar names are never suggested as one. "One person" keeps one roster entry. "Different people" needs a distinguishing name. Placements already saved keep their text.
- **Locations.** Both are kept, each with its own history, unless the user ticks that they are one. That is only offered in the first comparison, and this record first said it is undone by restoring the backup. **That was wrong:** the original location's identity was not kept, and a late file could bring it back as a second location. Otherwise the review says which names occur twice and points to Edit locations.
- Merging people or locations afterwards is not offered.

## 13. Unsaved entries

They are counted in the comparison, kept in the backup, never published, and never replaced by a received value. They stay in Placement's own recovery, which is separate from this review.

## 14. Integration boundary

`PlacementSyncFailureTests.The_app_neither_registers_nor_uses_the_engine` names the eleven source files that may mention these types. Registration, navigation, Settings, startup and shutdown are not among them. There is no option in the app, no schedule, no folder watching and no OneDrive access. The package rules also refuse backups, restore notes and the two check programs.

## 15. Screens

Rendered from the real views, services and files with synthetic data (`tools/visual-fixtures`, filter `P43D3`): 18 scenes in Light and Dark at 1280 × 860 and 960 × 640, 72 pictures, 36 per process. They are in `artifacts/design-review/phase43d3/` (not in Git). Scenes: empty folder, no conflicts, conflicts, changed meanwhile, backup failed, folder unavailable, name, cleared, closed and names, three computers, same person name, operating rule, all settled, combined, interrupted, interrupted restore, backups, restore question. The notice about same-named locations is in the conflict scenes.

Found and fixed this way: an error line that was cut off, and two counts that included values already listed as conflicts.

## 16. Tests

| | Tests |
|---|---|
| `PlacementSyncWorkflowTests` (real files, simulated computers) | 65 |
| `Phase43D3PlacementSyncTests` (view models over the real services) | 28 |
| Real-window tests (fit, names, keyboard, focus), in `Phase15ERealWindowLayoutTests` | 4 |
| Package rules | 3 |

Eleven rules were broken on purpose. Nine were caught at once; two were not, and tests for them were added. All eleven are now caught.

| Partition | Passed |
|---|---|
| Domain / Application / Documents | 517 / 1,634 / 730 |
| Infrastructure | 1,786 |
| UI, shared process / run alone | 2,444 / 305 |
| **Total** | **7,416 passed, 0 failed, 0 skipped** (7,316 + 100 new) |

The first full run had one failure: backup times used the computer's own time zone, which an existing test forbids. They now use park time (ET), like the rest of the app. Repository guards 31 of 31. Clean Release rebuild: 0 warnings, 0 errors. Live website tests were not run.

Engine check program on macOS, run from this source without touching the preserved programs: 10 of 10.

## 17. Performance (macOS, Arm64, Release; not Windows evidence)

`tools/perf-benchmarks placement-sync-workflow`, medians in ms; single runs marked *.

| | 200 dates, 22 conflicts | 200 dates, 1,100 conflicts | 1,000 dates, 2,200 conflicts |
|---|---|---|---|
| Compare | 92 | 53 | 254 |
| Build the review (interface thread) | 0.1 | 4.0 | 5.5 |
| Next conflict (interface thread) | < 0.1 | < 0.1 | < 0.1 |
| Backup, combine, publish * | 423 | 195 | 902 |
| List open conflicts | 46 | 21 | 99 |
| Save one answer | 66 | 73 | 275 |
| List and check the backups | 0.3 | 0.3 | 1.1 |
| Restore, with a backup first * | 51 | 44 | 150 |
| Size of one backup | 404 KB | 406 KB | 2.0 MB |

The first column includes the start-up cost of the program. File work runs off the interface thread.

## 18. Windows test program (Gate C)

`tools/placement-sync-preview`: the real screens and services in a window of their own, over simulated computers in a new temporary folder that is removed on closing (if it is closed while working, an empty folder with a lock file can remain). Made-up names only. It creates none of the app's services, reads no app data, and uses no OneDrive, network or credentials. It is not part of the app package.

Built from `e00e658` with `build-preview.sh`. Only the `.exe` is needed; the other files beside it are build leftovers.

| | x64 | Arm64 (optional) |
|---|---|---|
| Path, under `artifacts/placement-sync-preview/RC17-Phase43D3/` | `Carowinds.PlacementSyncPreview.exe` | `arm64/Carowinds.PlacementSyncPreview.exe` |
| Size | 140,555,152 bytes | 144,491,438 bytes |
| SHA-256 | `788b59005a61d4ced0ea106fca5e3f072319d6ff70cccb19c4ff151895e16a62` | `06fcf4fd1947a0981abe15c4f51c39a371c07288200c88b95668514bfa7de734` |

On macOS the same source started, drew its window and prepared all eight scenarios. The two Windows files have not been started.

**Instructions.** Copy the x64 program to any folder on the Windows computer and run it. It is unsigned, so Windows may ask. The orange line separates the test buttons from the real screen. Please note the number of any step that differs.

| # | Do | Expect |
|---|---|---|
| 1 | Scenario 1 | "No Placement data yet" for the sync folder; no review button |
| 2 | Scenario 2, open **Show details** | One addition on each side, no conflicts |
| 3 | Scenario 3, **Cancel**, then **Show all data** | Nothing changed on either computer |
| 4 | Scenario 3, **Review conflicts** | Five conflicts in plain words; nothing selected; the button stays grey until you choose |
| 5 | Choose an answer for one, **Review later** for another, **Back to summary**, **Confirm and synchronize** | Combined; the others are still open |
| 6 | **Close and reopen**, then review | The open conflicts are still there |
| 7 | Oct 18 (cleared and a name) and Toll Plaza (closed and names) | "No name (cleared)"; three answers for Toll Plaza |
| 8 | Settle everything, **Close**, **Exchange with others**, **Show all data** | Both computers show the same |
| 9 | Scenario 4, **Review conflicts** | Three values: this computer, Computer 2, Computer 3 |
| 10 | Scenario 3, Synthetic Morgan | One person, or a new name for one of them |
| 11 | Scenario 3, tick Synthetic Kiosk, then untick | It compares again each time; unticked, both locations stay |
| 12 | Scenario 3, **Other computer changes**, then **Confirm and synchronize** | Refused with a reason and a new comparison |
| 13 | Scenario 5, **Switch folder** | Says it is a different folder and asks for a comparison |
| 14 | Scenario 3, **Hide sync folder**, **Close and reopen** | Says it isn't available, not that it is empty |
| 15 | Scenario 3, **Block backups**, **Confirm and synchronize** | The backup couldn't be made; nothing combined |
| 16 | Scenario 8, **Backups…** | Five backups; the damaged one can't be restored |
| 17 | Restore the newest one | Asks first; afterwards synchronization is off and it compares again |
| 18 | Scenario 6, **Finish synchronizing** | Combined |
| 19 | Scenario 7, **Finish restoring** | Restored, synchronization off |
| 20 | **Light / Dark** and **Small / Large** on a few screens | Readable, nothing cut off |
| 21 | Use only the keyboard in a review: arrows, Tab, Space, Enter | Everything can be reached; the focus is visible |

## 19. Application package (Gate D)

| Item | Value |
|---|---|
| Label | `RC17-Phase43D3-LOCALTEST` |
| Built from | `a283640` (code as in `e00e658`), clean apart from the untracked Phase 38A audit document (not packaged) |
| Version shown in About | `0.1.0-rc.17-LOCALTEST.phase43d3` (read back from the packaged binaries) |
| ZIP | `artifacts/local-test/RC17-Phase43D3-LOCALTEST/LOCAL-ONLY-RC17-Phase43D3-LOCALTEST-win-x64.zip` |
| SHA-256 | `d48760c4b6266cc42f32f68927c2afae78195697b8e747156b1e3938cef56037` |
| Size | 78,108,345 bytes (74.5 MB), 308 files (166.4 MB uncompressed) |

Content validation passed for the folder and the ZIP; `RealReleaseZip` plus the guards: 32 passed. The file names are the same 308 as in the Phase 43D2B1 package: no employee, backup, recovery, identity, publication or database file, credential, key, Claude file or test program. The 14,531 earlier artifact files compared before and after the build are unchanged.
Unsigned, local-only, not a release.

**Checklist.** Disposable Windows account, made-up names. This checks that the app is unchanged; it does not test synchronization.

1. About shows `0.1.0-rc.17-LOCALTEST.phase43d3`.
2. Names entered, changed and cleared in Day and Week are right after a restart.
3. Roster, locations and operating rules can be changed as before.
4. Admissions One still refuses a Team Lead, and the entry is back after a restart.
5. Copy Picture and Morning Message look as before.
6. Settings → Personal Sync looks as before, with **no** Placement option.
7. The sync folder has no `admissions-placement` folder; local app data has no `placement-sync-state` or `placement-backups` folder.
8. The app starts and closes normally.

## 20. Open gates

| Gate | What | State |
|---|---|---|
| **A** | Phase 43D2B1 engine check, x64 and Arm64: "All 10 checks passed." | Not yet run |
| **B** | Phase 43D2B1 ordinary app checklist, 12 items | Not yet reported |
| **C** | §18 | Not yet run |
| **D** | §19 | Not yet run |

## 21. Limitations

- Nothing here has run on Windows, and nothing has used OneDrive.
- Windows high contrast, scaling and Narrator were not checked.
- Several local files are not replaced in one atomic step (§9).
- After a conflict is settled, a later change of mind is an ordinary edit in Placement.
- "One location" can only be said in the first comparison (43D3A: also later).
- "Computer 2" follows the order of the references and can change when a computer is added.
- Saved in the local copy of the folder does not mean uploaded. The screens say so.

## 22. For Phase 43D4

Separate opt-in, off by default, in Personal Sync settings; using the folder check and this first workflow there; status and **Sync Now**; scheduling and repeated tries; live refresh of Day, Week, Overview, roster and locations without disturbing a field being edited; Morning Message and the picture after a received change; a quiet notice of open conflicts; publishing for at most 2 seconds when closing; confirming a change of many dates. It starts only after the gates and its own authorization.

Separate and still blocking RC.17 publication: the repair of existing Personal Sync, 43S1–43S3. Not touched here.

**Product specification:** Updated — §24A.9: the first-synchronization and review screens exist and are not available in the app. Requirements are unchanged.

**Architecture documentation:** Updated — `docs/architecture.md`, `docs/architecture/personal-sync.md`, `docs/architecture/data-and-persistence.md`, `docs/architecture/testing-and-performance.md`. No dependency, registration, schema, published format or Placement file format changed.
