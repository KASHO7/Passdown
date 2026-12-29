# Phase 43D4A — Placement Sync production integration safety corrections

Status: **implemented locally; accepted by the owner on Windows 2026-12-21, local folder only.** Targets RC.17. Branch `feature/placement-insights`, starting HEAD `e2dd347`. Placement Sync stays **off by default**. The two engine checks passed on Windows on 2026-12-21 (owner); the application was accepted on Windows the same day with the later 43S3 package ([results](windows-acceptance-phase43d4a.md)); no real OneDrive was used; nothing is pushed, merged, tagged, signed or published. RC.16 is unchanged. No stop condition of the brief (§52) was met: no new synchronization, storage or recovery format, no schema change, no new dependency.

## 1. Owner decisions (2026-12-20, recorded before the code)

1. **Corrections authorized.** All focused corrections of the Phase 43D4 production integration safety review, plus eligibility race protection, safe temporary file cleanup, the settings failure status correction and the missing regression tests.
2. **Gate C package.** The corrected Phase 43D4A package replaces the Phase 43D3A ordinary application package for Windows Gate C. The earlier requirement is *superseded, not passed*. The Phase 43D4 package is superseded for integrated testing because it has the defects corrected here.
3. **Recovery without a usable backup** is allowed, but only after the existing data is preserved and checked, and only when a coherent saved state can be established. A confirmation alone never makes mixed files safe.
4. **Ambiguous Admissions One eligibility** is refused on every computer that has received the conflict, until it is settled.
5. **Roster-only conflicts** are left out of the Morning Message notice.

Everything approved in Phases 43C to 43D4 stays in force. Not authorized: Phase 43E, the Personal Sync repair (43S1–43S3), Placement Insights, push, merge, tag, signing, publication.

## 2. Findings and traceability

Numbers are those of the review (its §16). "Confirmed" means a test written for the correction **failed on the old code** (`e2dd347`, scratch copy) and passes now.

| # | Finding | Kind | Correction | Main source | Tests | Accepted when | Left over |
|---|---|---|---|---|---|---|---|
| 1 | "Off" chosen during a pass was saved only after the pass; closing first lost it | Confirmed defect | "Off" is saved before waiting for the pass (§3) | `PlacementSyncCoordinator.DisableAsync`, `TurnOffAsync` | `Phase43D4ACoordinatorTests` | Off is saved while a pass that can't stop is running, and is off after a restart | §4 |
| 2 | Installing an update ended the app without stopping Placement Sync | Confirmed defect | One shutdown sequence for closing and updating (§5) | `AppShutdownSequence`, `UpdateRestartHost` | `Startup/Phase43D4AShutdownTests` | Saved changes get the same last pass, at most 2 s, then the app ends once | Personal Sync's own stop (§22) |
| 3 | Morning Message notice counted every conflict | Confirmed defect | About the open date only (§13) | `PlacementSyncDateConflicts`, `PlacementSyncDateIssueReader`, `DescribeDateAsync` | `Phase43D4ADateConflictTests`, `Phase43D4AMorningMessageNoticeTests` | Relevant date: said. Other date or roster only: silent | Conservative cases (§13) |
| 4 | No way out of an unfinished restore without a usable backup | Confirmed defect | Guarded recovery (§14–§17) | `PlacementSyncWorkflow.CheckCurrentDataAsync`, `KeepCurrentDataAsync`, `FilePlacementBackupStore` | `Phase43D4AGuardedRecoveryTests` | Kept only if copied first and proven one saved state | Often stays blocked (§17) |
| 5 | A name with contradictory roles was eligible on one computer only | Confirmed defect | Refused wherever the conflict is known (§11) | `PlacementSyncEligibility`, `PlacementSyncRecordReader` | `Phase43D4AEligibilityTests`, `…ScreenTests` | Both computers refuse until it is decided | A computer that hasn't received it goes by what it has |
| 5b | Eligibility was checked against the screen's roster, not at the save | Confirmed defect (race) | Checked inside the save, with the roster locked (§12) | `FilePlacementStore`, `PlacementDayEdit.Apply`, `FileAdmissionsRosterStore.HoldAsync` | same | No change of the roster fits between check and save | — |
| 6 | The sync screen could not be left while a step hung or after an unexpected error | Confirmed defect | Every step ends in a state; looking can be cancelled (§7) | `PlacementSyncViewModel` | `Phase43D4AWaitingStateTests` | No step leaves the waiting screen up | A step that changes files can't be abandoned midway |
| 7a | Leftover temporary files could hold names | Confirmed defect | Removed only with proof (§18) | `PlacementTemporaryFiles` | `Phase43D4ATemporaryFileTests` | Ours and unused: gone. Anything else: stays | §18 |
| 7b | A failed setting save could look complete | Confirmed defect | Said truthfully (§4) | `PlacementSyncStatusPresentation`, `PlacementSyncSettingsViewModel` | Coordinator and waiting-state tests | Never "complete" or "on" when it isn't saved | §4 |
| 8 | Ten missing regression tests | Missing coverage | Added (§19) | — | `Phase43D4ARegressionTests`, `Phase43D4PlacementLiveRefreshTests` | All pass | — |
| 9 | File replacement and closing on real Windows | Windows only | — | — | Gates A–D (§23) | The owner's runs | Open |
| 10 | Older history at the same path; closing during a confirmation or restore | Safe already | Now has permanent tests | — | `Phase43D4ARegressionTests` | — | — |
| 11 | Everything else in the review | Conforms | None | — | Existing tests | — | — |

**Theoretical only:** a file operation that never returns. It can't be provoked reliably with real files; tests use a stand-in that doesn't return.

**Reproduction on the old code:** coordinator tests 9 of 60 failed; screens 14 of 16 (eight steps left on the waiting screen, a setting that wasn't saved, a long comparison, the update hand-off, two eligibility races, recovery without a backup); the notice for an unrelated date ("5 synchronization conflicts need review…"); two temporary-file tests. All pass now.

## 3. Turning off, for good

`DisableAsync` first makes "off" effective, stops the running pass's token and saves the choice; only then it waits for the pass. The status says **Turning off** meanwhile: first "The choice is being saved", then "The choice is saved. A file that was already being written is finishing; nothing new is synchronized", then **Disabled**. Closing the app at any point after the save keeps "off". Turning off twice is one change; turning on again meanwhile is the newer choice and isn't undone by a retry. Nothing is removed: placements, open conflicts, waiting changes, backups and the folder stay.

## 4. When the choice can't be saved

- **Off not saved:** nothing synchronizes until the app closes. Saving is tried again after 15 s, 30 s, 1 min and 2 min, and once when closing. Settings says: "It stays off until you close the app, but the choice couldn't be saved on this computer, so it may be on again after a restart."
- **Limit:** if every one of those saves fails, the file still says "on" and the next start is on. Only a saved choice can survive a restart; the app says so instead of claiming otherwise.
- **On not saved:** it isn't on. After a confirmation the combined data stays and the result says "Placement Sync isn't on".
- **Another folder not saved:** this computer has already joined the new folder while the file names the old one. Neither gets anything; the status is **Confirmation required**.
- Personal Sync's settings are never read or written by any of this.

## 5. Installing an update

The desktop lifetime doesn't ask again when the updater ends the app, so nothing was stopped. `AppShutdownSequence` is now the only order in which the app ends. Closing the window: save the edits, stop Placement Sync beside the other work, end. Installing an update: the edits were already saved, stop Placement Sync, save once more, end. Doing both at once stops everything once. The update path leaves out Personal Sync's stop, because that has no limit and the updater is waiting (§22). Update verification, download and replacement are unchanged.

## 6. The two-second limit

The limit is for this app's own last pass, not for OneDrive's upload.

| Question | Behaviour |
|---|---|
| Limit reached | At 1.8 s the pass is asked to stop, 0.2 s is left for it; at 2 s the app stops waiting, whatever happens |
| Operation the system has already started | Can't be interrupted. It ends whole or not at all, or with the process |
| What stays valid until then | Everything it uses: the app disposes nothing of it before the process ends |
| Recording a file as shared after the limit | Only for a file that was really written; the next pass compares it with the real file |
| A new file after the limit | None is started |
| Waiting changes | Stay recorded and are shared after the next start |
| Temporary files | One can remain; a later pass removes it (§18) |
| Stopped while received data is written | Each file is whole; the next pass finishes the rest without a false conflict |

Tests: `A_file_operation_that_hangs_holds_neither_closing_nor_the_choice_and_starts_nothing_more`, `Closing_while_received_changes_are_written_never_leaves_half_of_them_for_good`, `Closing_waits_for_the_choice_no_longer_than_the_limit`. Tested on a Mac; Windows is Gate D.

## 7. No waiting screen without an end

Every step of the comparison, review and backup screens ends in a result, a reason or "That step stopped … Check again"; none leaves the waiting text up. A comparison that only looks can be left with **Close** (also Escape), and what comes back later is ignored. A step that changes something can't be left or started twice. Backups open even while a pass can't stop.

## 8. Another folder

The old folder stays in use until the new one is confirmed, and the new one gets nothing before that. A change here or there after the comparison needs a new comparison. If the app ends in between, the next start uses the old or the new folder, never both, and asks when it can't tell.

## 9. Turning on again

Without a new comparison only for the very same folder: same path, same identity, Placement data present, nothing unfinished. A missing or damaged identity, another identity or missing data needs a comparison. An older copy at the same path is accepted; it brings back no old value and causes no false conflict.

## 10. First use, cut off

Cut off before the choice is saved, Placement Sync is off after the restart. What was combined stays. Turning it on again finishes what was confirmed. A half-done confirmation never turns it on by itself.

## 11. Admissions One: one answer everywhere (decision 4)

`PlacementSyncEligibility` looks at the open conflicts about a person's name, group and status. If some of the choices allow Admissions One and others don't, the name is *unresolved*, and the same received values give the same answer on every computer. Two people with one name are both looked at. The entry is refused with "Synthetic Kim's eligibility for Admissions One is unresolved. Review the roster conflict before assigning them."; it stays on screen unsaved under the existing rules, and is never published. Deciding the conflict settles it everywhere.

It also applies while Placement Sync is off, after a restart and with the folder away, because the conflict is recorded on this computer. A clear is always allowed. Saved and received entries, and all history, stay as they are. A computer that hasn't received the other choice can't know of it and goes by its own roster.

## 12. Checked at the save

The old check used the roster in memory. Now `FilePlacementStore` asks the roster inside the same step as the save and holds the roster's lock until the file is written; synchronization writes its records about people under the same lock. The lock order (placement, rules, roster) and the writers' turns are the approved ones.

Every way to put a name at Admissions One was followed:

| Way | Result |
|---|---|
| Day, Week, a kept entry from the last run, **Keep My Entry** | Checked at the save; a refused entry stays typed |
| Several fields in one action | Saved as a whole or not at all |
| Copy from previous, Copy week | Refused names are left out and said; checked again at the save |
| Import | From today on, refused names are left out and reported; past dates stay as written |
| Deciding a conflict | Another computer's value for today or later follows the rule; this computer's saved value, a clear and past dates can always be chosen |
| Received changes, restore, combining locations | Not new assignments; stored as they are |

If the roster can't be read, nobody is allowed. If the recorded conflicts can't be opened at that moment, the save fails and is tried again. If they are damaged or missing, no conflict is known and the saved roster decides.

The import rule replaces the sentence "Excel import is not checked" of the specification (§24A.14, R6). It follows from the brief's requirement that import must not go around the rule.

## 13. Morning Message: only its own date (decisions of 43C §9.2 and 5)

| Conflict | Counts for the open date when |
|---|---|
| Opening or Closing, Breaker / Float, manual closure | It is on that date |
| Open/closed choice for a date or range | One of the choices covers the date |
| Operating rule | The choices give the date a different status |
| Location detail | The location, or any location combined into it, has something on that date |
| Two separate locations with one name | Both have entries on that date |
| Roster | Never |

Where the values don't say whether the date is affected, it counts. The general count is never used as a fallback; it stays in Placement. The wording is "1 synchronization conflict affects this date's placement. Review in Placement. The placement picture uses the values saved on this computer." While Placement Sync is off it says "Placement Sync is off. To review, turn it on in Settings." The line follows conflicts that arrive or are decided while the message is open. It is never copied: text, formatted text and picture are the same with and without it. Two locations deliberately kept separate still show this line on dates that use both.

43C §9.2 also wanted **Copy Picture** and **Copy Formatted** to say it in their status line. This brief asked for the Morning Message notice only. That line stands on the same screen as the Morning Message's copy buttons, and Placement has its own general notice; the status lines weren't changed (§27).

## 14. Recovery without a usable backup (decision 3)

Offered only when a restore is unfinished **and** there is no backup, or every one is surely damaged. A backup that can only not be opened right now doesn't count as damaged. The folder may be away and the restore note unreadable.

1. Placement stays closed and says that no usable backup is available. **Check current Placement data** is the only step.
2. Everything is copied first. No copy, no check.
3. The copy is checked and the result is shown in counts, without names.
4. **Use this data and finish** appears only when the check found one complete saved state. Close or Escape changes nothing.
5. Confirming checks everything again. The Placement files aren't written. Placement Sync stays off, and turning it on needs a new comparison. Personal Sync isn't affected.

## 15. What is preserved

The three Placement files as they are (damaged ones too), the rest of the synchronization record, the restore note and every unsaved entry are copied into `placement-backups/`, in the existing backup format with a new reason, "Kept when a restore could not be finished with a backup". The copy is read back and compared. It is never usable as a backup, never pushes one out, and is made once for the same content. All copies stay while the restore is unfinished; afterwards the newest one stays. They hold employee names, as the backups do.

## 16. When files belong together

Being readable is not enough. The files count as one saved state only if all three are byte for byte the three files that one backup's description recorded; that description was written while nobody could change any of them. So files that are partly from before and partly from the restore are refused.

## 17. When it stays blocked

| Found | Result |
|---|---|
| A file is damaged or from a newer version | Blocked: "A file can't be used" |
| A file is missing | Said; nothing is made up for it; blocked, unless the backup recorded that there was none |
| Each file is readable, but no backup recorded them together | Blocked: "The files may not belong together" |
| No backup folder at all | Blocked for the same reason: nothing is left to compare with |
| Something was saved after the interruption | Blocked; the newer change stays as it is |
| The synchronization record is from a newer version | Blocked: update the app, check again |
| No copy could be made, or another window is using Placement | Nothing was checked; try again |

In all of these the files stay untouched, a copy exists where one could be made, Placement stays closed, and the rest of the app works. An interruption at any step leaves the restore unfinished, and the steps can be repeated.

## 18. Leftover temporary files

A write that is cut off can leave `<file>.tmp-<32 hex digits>` with names in it. It is removed only if its name is exactly one this app gives, the writers' lock of that file is held, nobody has it open, and it isn't a link. Its age is never the reason. Beside the local files it is looked for at the first read and removed with a later save, at least ten seconds afterwards. In the sync folder and the record folder, only this computer's own names are touched, during a pass.

A failure keeps the file, never fails a save or a publication, is logged once per run as a count, and isn't retried in a loop.

**Limits:** leftovers of kept unsaved entries stay (nothing proves they are unused). Those in the sync folder stay while Placement Sync is off, as do those in a folder no longer in use. Deleting is ordinary deletion: it is not secure erasure, and a cloud service may keep its own copy.

## 19. Tests

| Partition (Mac, Release) | Passed | Failed | Skipped |
|---|---|---|---|
| Domain | 517 | 0 | 0 |
| Application | 1,706 | 0 | 0 |
| Documents | 730 | 0 | 0 |
| Infrastructure (incl. 31 repository guards) | 1,992 | 0 | 0 |
| UI, mixed | 2,545 | 0 | 0 |
| UI real-window classes, each alone | 215 + 35 + 7 + 4 + 63 + 2 = 326 | 0 | 0 |
| **Total** | **7,816** (43D4: 7,624) | **0** | **0** |

Release build with `--no-incremental`: 0 warnings, 0 errors. No live website test was run. Engine check on the Mac: 16 of 16. Preview self-check: all 16 scenarios.

New classes: `Phase43D4ACoordinatorTests`, `Phase43D4AShutdownTests`, `Phase43D4AWaitingStateTests`, `Phase43D4AEligibilityTests`, `Phase43D4AEligibilityScreenTests`, `Phase43D4ADateConflictTests`, `Phase43D4AMorningMessageNoticeTests`, `Phase43D4AGuardedRecoveryTests`, `Phase43D4ATemporaryFileTests`, `Phase43D4ARegressionTests`; eight new live-refresh cases (Edit locations, Import, date range and changed roles while changes arrive) and two real-window keyboard cases. Scheduling is unchanged and its tests still pass.

**Changed expectations in existing tests**

| Test | Change and reason |
|---|---|
| Status wordings (`Phase43D4PlacementSyncSettingsTests`) | "Turning off" added to the list |
| `TryEnableAsync` callers | The result says *why* it isn't on (setup needed, or not saved) instead of false |
| Opt-in source guard | Counts and names follow the renamed steps; still only a confirmation, or the confirmed folder, can turn it on |
| Backups while off | The expected calls include "is there any usable backup" |
| Morning Message note | About a date, with the new wording; the general sentence and `PictureNote` are gone |
| Import and copy | `SaveDaysIfEmptyAsync` also returns the names left out; the dates expected are the same |
| Guard file list | The new recovery wording file is included, so the "no names" and "no claim about other computers" guards cover it |
| `UiThreadPump` (helper) | Runs a view model on one thread, as the app does. Before, two of its tasks could run at once in a test, and one new test failed about one time in five. No expectation changed; that class then passed 32 of 32 repeated runs |

## 20. Screenshots

16 scenarios (`tools/visual-fixtures`, `P43D4A-*`) in Light and Dark at 1280×860 and 960×640, 64 pictures, all looked at: turning off, disabled, choice not saved, the three waiting-state ends, refused Admissions One in Day and Week, the three Morning Message cases, and the five recovery states. No clipped text or control. Headless rendering on a Mac, not Windows. The pictures aren't in the repository.

## 21. Performance (Mac, median, made-up data)

| | 43D4 | 43D4A |
|---|---|---|
| Start, off | 2.7 ms | 3.0 ms |
| Pass with no change | 77 ms | 73 ms |
| Save and publish | 51 ms | 57 ms |
| Receive a change | 123 ms | 125 ms |
| Update an open Day | 24.5 ms | 23.9 ms |
| Close with waiting changes | 31 ms | 32–33 ms |
| Save an ordinary name | 7.0 ms | 7.0 ms |
| Save at Admissions One (with the check) | — | 3.7 ms in the store |
| Conflicts of one date | — | 2.75 ms |
| Turn off during a pass | — | 1.4–1.5 ms |
| Recovery: copy and check / keep | — | 36.5 / 8.1 ms |

Differences are within the noise of repeated runs. The check runs only when a name is put at Admissions One, never while typing.

## 22. Personal Sync: handed to 43S1–43S3, not repaired

The silent-overwrite defect (43C §3.4) stays an **RC.17 release blocker**. Successful Placement tests say nothing about it. Added to the handoff:

- **Closing has no limit.** `PersonalSyncCoordinator.StopAsync` cancels its periodic loop and then waits for it. A pass that is held up keeps the window open as long as it takes. Closing the window still waits for it, as before.
- **An update doesn't stop it.** The update path ends the app without calling that stop, as before; nothing confirms that a running Personal Sync pass was finished.
- 43S1 should decide a limit and what may be recorded as shared after it; 43S3 should test both ways of ending.

Placement Sync alone publishes no drafts, Notes or Early Ride Time and never starts Personal Sync; all four on/off combinations are tested.

## 23. Windows acceptance: one checklist

> **Confirmed by the owner on 2026-12-21; this section is kept as the record.** The Windows checklist to follow is [one numbered procedure](windows-acceptance-phase43d4a.md) with the new programs only, shortened with the owner's approval the same day to two engine runs, one automatic command and 10 checks in the app. D 15 and D 16 below can't be done reliably by hand as written. A1, A2 and B with the 43D3A programs are *superseded, not passed*. The owner reported both 43D4A engine checks passed on Windows, x64 and native Arm64, 16 of 16 each (2026-12-21). The command and the 10 checks are pending; results are kept in the procedure.

**Nothing here is accepted.** Use disposable Windows accounts, made-up names and local folders, never OneDrive. Please note the number of any step that differs.

### Which program for which gate

| Gate | Program | Status |
|---|---|---|
| A1 | 43D3A engine check, x64 | Pending, can run now |
| A2 | 43D3A engine check, Arm64 | Pending, can run now |
| A3 | 43D4A engine check, x64: only checks 15 and 16 are new | Pending, additional |
| B | 43D3A preview, 20 steps | Pending, can run now |
| B2 | 43D4A preview, scenarios 13–16 | Pending, additional |
| C | 43D4A package, Placement Sync off | Pending |
| D | 43D4A package, Placement Sync on, local folder | Pending |
| E | Actual OneDrive | Phase 43E, not authorized |

**Why A1, A2 and B still count.** The 43D3A programs were built before this phase and can't test its code. What they test (replacing a file while it is read, retry, strict reading, first comparison, conflicts, restore) works the same way here and passes on the Mac in the new program too. The engine changed in two places: the roster rule for decided conflicts, and how leftovers are recognized and removed. Those and guarded recovery are covered by A3 and B2. The new engine check contains the earlier fourteen checks unchanged, so A3 alone could replace A1, and the new preview could replace the 43D3A one for B. **That would be a further supersession and needs the owner's approval; until then A1, A2 and B are required.**

**Superseded, not passed:** 43D3A ordinary application package → Gate C here. 43D4 package → Gates C and D here. Each of their steps is included below.

### A1, A2, A3: engine checks (about a minute each)

Run the program, wait for the last line. A1 and A2: "version 4 (Phase 43D3A)", fourteen `PASS`, `All 14 checks passed.`; on Arm the `Program:` line must say `(native)`. A3: "version 5 (Phase 43D4A)", sixteen `PASS`, `All 16 checks passed.` Checks 2, 3 and 10 are the ones that failed in Phase 43D2B.

### B: preview

The twenty steps in [Phase 43D3A §16](phase43d3a-placement-architecture-conformance-corrections.md).

### B2: dangerous cases, without touching real files

| # | Do | Expect |
|---|---|---|
| 1 | Scenario 13, **Open Placement** | Closed, no names; no usable backup is available |
| 2 | **Check current Placement data** | "This data can be used", with counts |
| 3 | **Close**, open again, check again, **Use this data and finish** | Closing changed nothing; then Placement opens, and synchronization is off |
| 4 | Scenario 14, the same | "The files may not belong together"; there is no way to continue |
| 5 | Scenario 15, the same | "A file can't be used"; there is no way to continue |
| 6 | Scenario 16, **Open Placement**, type Synthetic Kim at Admissions One, press **Exchange with others** | From then on refused as unresolved, though the name was already typed |

### C: the app with Placement Sync off (nine checks of 43D3A §15)

1. About shows `0.1.0-rc.17-LOCALTEST.phase43d4a`.
2. Names entered, changed and cleared in Day and Week are right after a restart.
3. Overview, roster, locations and operating rules work as before.
4. Admissions One refuses a Team Lead, and the entry is back after a restart.
5. Copy Picture and Morning Message, with its picture, look as before.
6. Settings → Personal Sync looks as before. Settings → **Placement Sync** says **Disabled** (43D3A had no such entry).
7. The Personal Sync folder has no `admissions-placement` folder; local app data has no `placement-sync-state` or `placement-backups`.
8. No message about a restore appears.
9. The app starts and closes normally.

### D: Placement Sync on, two Windows accounts, one local folder both can open

| # | Do | Expect |
|---|---|---|
| 1 | Turn on, read the privacy text, **Cancel** | Still off, folder unchanged |
| 2 | Turn on and confirm, on both accounts | Local synchronization complete |
| 3 | Change a name, wait about 5 seconds | A file in the folder changes; the other account shows it after its next pass or **Sync Now** |
| 4 | While a change arrives, type a name and pick it with the mouse, then with the keyboard | Your text and the list stay |
| 5 | Change the same field on both | It asks and chooses nothing |
| 6 | Clear a name on one | It clears on the other and stays cleared |
| 7 | Keep Edit locations, Import, the date range and a roster rename open while changes arrive | They appear after closing; nothing typed is lost |
| 8 | Combine two locations with one name | One row on both accounts |
| 9 | Choose another folder and Cancel; choose it and confirm | The old one stays in use, then only the new one is used |
| 10 | Rename the folder away, then back | Unavailable, Placement still works, then it continues |
| 11 | Turn off and on | No new comparison |
| 12 | Press **Sync Now**, turn off at once, close at once, start again | Still **Disabled** |
| 13 | Press **Sync Now** several times and open and close the sync screens | Never stuck on a waiting text |
| 14 | Save a name and close at once | Closes within about two seconds; shared then or after the next start |
| 15 | Give one person a different group on each account, **Sync Now** on both, then place them at Admissions One on both | Refused on both as unresolved; after the decision, allowed or refused by the decided group |
| 16 | Type an allowed name at Admissions One; before leaving the field, make that person a Team Lead on the other account and **Sync Now** there and here | Refused at the save; the text stays |
| 17 | Morning Message for a date with an open name conflict | One line about this date; not in the copied text or picture |
| 18 | The same for a date without one, and with only a roster conflict open | No line |
| 19 | Turn off; open **Placement backups…** and restore one | Works; Placement Sync stays off; the other account is unchanged |
| 20 | Turn Personal Sync on and off, in another folder | Placement Sync doesn't change |

### What the owner need not do

| Kind | Covered by |
|---|---|
| A setting that can't be saved | Automated: `Phase43D4ACoordinatorTests`; screens `P43D4A-SetNotSaved` |
| Installing an update | Automated: `Phase43D4AShutdownTests` drives the real shutdown sequence and update host with a stand-in updater. No update is published for this. The first real check is the RC.17 update itself |
| Hanging file operation, interruption at every step, damaged and mixed files | Automated, and scenarios 13–15 |
| Needs real Windows files | A1, A2, A3, D 12–14 |
| Needs a real OneDrive | 43E |

Phase 43A, 43B2, 43D1 and 43D2A were accepted and aren't repeated.

## 24. Phase 43E: prerequisites and plan (authorized 2026-12-21, no check run yet)

> **2026-12-21:** the prerequisites passed ([results](windows-acceptance-phase43d4a.md)). The plan below is shortened to a [five-check procedure](windows-acceptance-phase43e.md), which the owner authorized the same day.

**Before it:** the engine checks, the command and the 10 checks of the [Windows procedure](windows-acceptance-phase43d4a.md) pass (they replace A1, A2, A3, B, B2, C and D), and the owner authorizes 43E.

**Setup:** two Windows computers, a test account on each, made-up names, one restricted OneDrive test folder the owner names, Personal Sync off. Never the operational folder.

1. Turn on, compare and confirm on both.
2. Independent changes; the same field on both; clears.
3. One offline, then both; reconnect in either order.
4. OneDrive paused; "free up space" on the folder; closing during an upload.
5. Combine locations and create a roster conflict on both; Admissions One is refused on both.
6. Folder unavailable, moved, copied.
7. Backup and restore on one; turning off during a pass, then a restart.
8. Personal Sync on, in another folder.
9. Both computers show the same data, with no unexplained conflict.

**Stop at once** if a name is lost, is replaced without asking, or comes back after it was cleared.

## 25. Windows artifacts

| Package | |
|---|---|
| Built from | commit `3da2fc1` with no change to a tracked file; `Build-PortableRelease.ps1 -LocalTestLabel RC17-Phase43D4A-LOCALTEST -LocalTestVersion 0.1.0-rc.17-LOCALTEST.phase43d4a` |
| Path | `artifacts/local-test/RC17-Phase43D4A-LOCALTEST/LOCAL-ONLY-RC17-Phase43D4A-LOCALTEST-win-x64.zip` (not committed) |
| SHA-256 | `95f5896d799dd94b45746a80f3ba516454541b7e452f53b0f45a5e50adba0fde` |
| Files / size | 308 files; ZIP 78,528,834 bytes (74.9 MB), 175,445,696 bytes extracted |
| About identity | `0.1.0-rc.17-LOCALTEST.phase43d4a+3da2fc1ee78f05bf8088bc7564cd30d8b1fbbfe1`, read from the packaged program; public source version still `0.1.0-rc.16` |
| Content validation | Passed for the folder and the ZIP; the real-ZIP test passed with this ZIP. The same 308 file names as the 43D4 package: no user data, database, backup, synchronization or temporary file, identity, credential, key, Claude file or developer tool. Placement Sync is off at its first start |

| Developer program (never in the package) | SHA-256 |
|---|---|
| `artifacts/placement-sync-check/RC17-Phase43D4A/Carowinds.PlacementSyncCheck.exe` (x64, 87,129,161 bytes) | `5355da7df52f0b1fdf491fbe79d063cdfd4f65f861774c73c217064d378b249d` |
| `artifacts/placement-sync-check/RC17-Phase43D4A/arm64/Carowinds.PlacementSyncCheck.exe` (optional) | `9ee0295064352488723f18ec9462299b395f3d4c75b9f7b24dbabdfeca0afcc1` |
| `artifacts/placement-sync-preview/RC17-Phase43D4A/Carowinds.PlacementSyncPreview.exe` (x64) | `88d000c5ea6d0b7e49adbe986a793a4ab2bcb703bf3c40ff86c9e64dc1abccdf` |
| `artifacts/placement-sync-preview/RC17-Phase43D4A/arm64/Carowinds.PlacementSyncPreview.exe` (optional) | `ffc37dd036f7f7935a57bc0e42444414f7fe23b4de4861fe5d38d6a24c229f59` |

| Program for A1, A2 and B (unchanged since 43D3A) | SHA-256 |
|---|---|
| A1 `artifacts/placement-sync-check/RC17-Phase43D3A/Carowinds.PlacementSyncCheck.exe` | `834eb8b54cd110431946340c9a7b72e1750f1e63cf3d9445926e4ee3a3a5f4e3` |
| A2 `artifacts/placement-sync-check/RC17-Phase43D3A/arm64/Carowinds.PlacementSyncCheck.exe` | `4a364d982980bcd7c40aa19175daf318cbeb6ceae722c386a48f12397524d7df` |
| B `artifacts/placement-sync-preview/RC17-Phase43D3A/Carowinds.PlacementSyncPreview.exe` | `c691e5958694f9f9a55865d32101e21c2cf7364ed5be79f8bdaa48bd4cc6ce91` |

All 20,685 artifact files that existed before this phase (Finder's `.DS_Store` files left out), the 43D3A programs and both superseded packages among them, have the same SHA-256 afterwards. Unsigned, local-only, not a release. The Windows programs were built on a Mac; the owner has since run the two engine checks on Windows (§23).

## 26. Limitations

- Windows: engine checks passed, and the application checks passed on 2026-12-21 with the 43S3 package. No real OneDrive. Times are from a Mac.
- "Off" that can never be saved is on again after a restart (§4).
- Recovery without a backup often stays blocked, on purpose (§17).
- Temporary-file limits (§18); a file operation in progress can't be interrupted (§6).
- "Different places" isn't remembered; combining later stays possible.
- Received layout changes wait while something is being entered.

## 27. Deviations

None from the approved requirements. The owner confirmed on 2026-12-21 that Import keeps past Admissions One entries and checks today and later (§12), and that conflict notices stay in the app and never enter copied content (§13). The copy status lines still don't mention conflicts; no change was asked for.

**Product specification:** Updated

**Architecture documentation:** Updated
