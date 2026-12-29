# Phase 43D2A — Placement storage safety and durable pending-edit recovery

Status: **implemented and validated on the development computer; accepted by the owner on Windows on 2026-12-19 (all 20 checklist items; §20.1).** Targets RC.17. Branch
`feature/placement-insights`, starting HEAD `87d03f1`. **Nothing is synchronized between computers yet.**

## 1. Owner authorization and Phase 43D1 acceptance

- 2026-12-19: the owner completed the Phase 43D1 Windows checklist and confirmed **"it works"**. This is an overall acceptance; no item-by-item,
  Narrator, scaling or performance results were reported. Recorded in [Phase 43D1](phase43d1-placement-safe-saving.md) §20.1.
- The same brief splits Phase 43D2: **43D2A** (this phase, local safety only) and **43D2B** (the synchronization engine, not started).

## 2. Result in short

- A change to the roster, the locations or the operating rules now saves **only that change**. It can no longer undo another one.
- New locations get an id that cannot repeat on another computer. Existing ids are untouched.
- A damaged, cut-short or newer file is **said to be so**, left exactly as it is, and never shown as "nothing placed".
- An entry that could not be saved, or that waits for a decision, **survives closing the app** and is settled at the next start.
- Two copies of the app open at once on one computer take turns when they save.
- File formats, saved records and everyday use are unchanged.

## 3. Storage audit

| File (format 1) | Read by | Written by, before | Stale state could overwrite |
|---|---|---|---|
| `admissions-placement.json`, dates | Day, Week, Overview, Copy, known names, Morning Message | Changed fields only (43D1); import and Copy week fill empty dates inside the write | No |
| `admissions-placement.json`, locations | Every view, Morning Message | **The whole list, from the open editor** | Yes |
| `admissions-placement-rules.json` | Every view, Morning Message | **The whole file, from memory**: Edit locations, Open / Close / Follow for a date, date ranges, the one-time colour save | Yes |
| `admissions-roster.json` | Settings, suggestions, Admissions One check, roster panel | **The whole roster, from one shared copy**: add, add list, rename, role, deactivate, reactivate | Yes |
| `placement-display.json` | Placement | Whole file; two on/off preferences | Yes, harmless; unchanged |

Assignments store names, not roster ids, so no roster change alters history; this is unchanged. Locations and dates refer to a location by id. All writes already used the
atomic writer (temporary file, flush to disk, rename).

| Other finding | Detail |
|---|---|
| Strictness differed | Roster and rules refused a newer version. **The placement file did not check its version**, and a damaged one opened as an empty day with no message (a save was already refused) |
| Entries the screen skips | Were **deleted** by the next unrelated save: a repeated name, an unknown role, a rule kind from a later version |
| New location id | The lowest free `custom-N`, so two screens or computers would choose the same id for different places |

## 4. Reproduced defects and architectural risks

Tests were written first and run on the unchanged code through the real screens and real files. **All 19 cases failed**, each for the intended reason.

| Reproduced | Cases |
|---|---|
| Roster: an addition, rename, role or active change undone by a screen opened earlier; the same name changed twice with no message; a pasted list added against a changed roster; an entry with a repeated name deleted by an unrelated change | 7 |
| Roster: **two quick clicks on one screen**, where the second undid the first | 1 |
| Locations: a rename and an addition lost; two new locations sharing one id; a reorder dropping a new location; the same name changed twice with no message | 4 |
| Rules: another location's rule or a date choice lost; the same rule changed twice with no message | 3 |
| Reading: a placement file from a newer version opened and could be overwritten; a malformed, truncated or empty file shown as an empty day | 4 |

The "two quick clicks", deleted-entry and reading cases can happen with one copy of the app. The others need a second copy open, and would have become everyday faults with
synchronization. None was reported by the owner.

**Risks, not reproduced as faults:** two copies of the app saving in the same few milliseconds (43D1 §10), and an undecided or unsaved entry lost on closing (43D1 §7
and §11, documented there as behaviour). Both are now closed.

## 5. Roster

One action is one `AdmissionsRosterEdit`: for each person concerned, the details before and after. It is applied to the roster as saved at that moment.

- Different details of one person (a rename and a role change) both stay. Other people are never touched.
- The same detail changed elsewhere: nothing is saved and the message names the saved value. The list then shows the saved roster.
- A new person whose name was added meanwhile is refused, **not merged**. Names are compared as before (spacing and capitals only); similar names are
  different people.
- **Add list** adds everyone previewed or no one. If the roster changed, the list stays and can be previewed again.
- A person missing from the file is reported, not added again. Inactive people and past placements are unchanged.

## 6. Locations

Edit locations sends the list it opened with and the list it wants. Names, hiding and additions are applied one by one, all or nothing.

**Order.** If the user did not move anything, the saved order stays. If they did, their order applies provided the saved order of the same locations has not changed
since. A location added meanwhile stays, after the one it followed. Two different orders are a conflict.

**Conflict.** Nothing is saved and the editor stays open with everything typed. *Save again* uses the user's version; *Cancel* keeps the saved one. A further change is detected again.

The app has no way to remove a location, only to hide it; a location missing from an open editor is kept.

## 7. Location ids

New locations use `custom-` plus 32 random hexadecimal characters (a version 4 GUID), and new date exceptions `x` plus the same. They need no network,
name, counter or clock. **Existing ids such as `custom-1` are never changed.**

If a file already contains two locations with one id, the app does not renumber, drop or guess: both stay in the file, the first is shown, changes to the
locations are refused with a message, and assignments still save. Repair needs a person to say which past names belong to which place; a guided repair would be a
separate, approved change. The same applies to repeated roster or rule ids. No case is known.

## 8. Operating rules

Each save names the rule, date choice or range it changes and what it started from. Rules of other locations, colours and exceptions stay. A conflict on one rule stops all rule changes
of that save; a location change in the same save is then already stored, and the message says so. A date choice changed elsewhere is shown, to choose again. The
automatic colour save only fills in missing colours. The meaning of every rule is unchanged.

Locations and rules are two files and cannot be written as one step (as in 43D1 §9).

## 9. Strict reading

| Finding | Shown | Changed by a save |
|---|---|---|
| Missing | As nothing saved yet | Yes, created |
| Valid, also when empty | Normally | Yes |
| Malformed, truncated, empty file, a date listed twice | "couldn't be read … left as it is" | **Never** |
| Newer version | "from a newer version" | **Never** |
| Repeated ids | Data shown, with a message | That list is not; assignments are |
| Cannot be opened | "couldn't be opened", checked again on return | **Never** |

Files without a version number are still accepted, as before. Partial names, names not on the roster, inactive people and unknown locations are valid. Entries the screen cannot show are
now kept word for word by later saves. Logs contain the file kind, status and exception type only.

## 10. Pending-edit recovery

An assignment entry is kept on disk when its save failed, it conflicts, or it is not allowed (a Team Lead at Admissions One). Roster, location and rule changes have explicit save
actions and are not kept; their text stays on screen if the save fails.

**When.** At the end of each save attempt, only if something is unsaved and it differs from what is already kept. Ordinary saves write nothing extra.

**File.** `placement-unsaved-<run>.json` in the app's local data folder, one per run of the app, removed when nothing is unsaved.

| Field | Meaning |
|---|---|
| `Version` | 1. Any other value is not used and the file is kept |
| `Entries[].Date` | `yyyy-MM-dd` |
| `Entries[].AllOrNothing` | True for Copy from previous date |
| `Entries[].Fields[].Kind` | `Open`, `Close`, `Closed` or `Breaker` |
| `…LocationId` / `…Slot` | The location, or the Breaker / Float position 0–3 |
| `…Expected` / `…Value` | The value the entry started from, and the entry. Empty `Value` is an intentional clear |

Reading is strict: an unknown kind, a missing part or a repeated field means the whole file is kept unread and reported once.

### 10.1 Next start

When Placement is first opened, each kept entry goes through the same rules as typing:

| Saved value now | Result |
|---|---|
| Already the entry | Dropped; nothing is written. This is also what prevents a second save after a crash between saving and cleaning up |
| Still the value it started from | Saved, with the message "Entries that weren't saved last time are saved now (…)" |
| Anything else | Conflict: that date opens with the entry, the saved value and both buttons |
| Not allowed | That date opens with the entry and the reason; never saved |

The earlier file is deleted only after everything still unsettled is safely in this run's file. An old entry therefore cannot replace a newer value, whatever happens in between.

### 10.2 Exact guarantee

| Situation | Entry |
|---|---|
| Save reported no problem | On disk (flushed, then renamed) |
| Save failed, conflict or not allowed | Kept, from the end of that attempt; survives normal closing, forced ending and restart |
| Normal closing | Everything typed is saved or kept |
| App ended by force, or a power cut | **What was typed in the last half second, or while a save is still running, can be lost.** Not every keystroke is promised |
| Windows shutdown | As normal closing if Windows lets the app finish; otherwise as forced ending |

## 11. Conflicts after a restart

The conflict returns with the entry, the current saved value, the date and the field. **Keep My Entry** compares once more, so a change made in the meantime is shown, not
overwritten. **Use Saved Value** drops the entry. An undecided conflict stays through any number of restarts. With several dates, the next one opens after a decision.

## 12. Closing the app

Closing saves what it can and keeps the rest, without waiting for a decision. There are no repeated tries. A busy file is waited for at most 1.5 seconds, within the existing five-second
limit. If an entry can be neither saved nor kept, closing is held back **once**, Placement is shown and the message says that closing again loses it. Nothing touches OneDrive. Installing an update
uses the same step.

## 13. Two copies of the app

**Investigation.** Nothing prevents a second copy. Each Windows user has their own data folder; two copies of one user share it. The only existing locks cover Personal Sync and
the scheduled refresh.

| Option | Assessment |
|---|---|
| A. Allow only one copy | Changes startup for the whole app and the scheduled refresh; a design change that needs approval |
| **B. Take turns when writing (chosen)** | Small; limited to these three files; frees itself if a copy crashes |
| C. Warn only | Does not protect anything |

A save holds an empty lock file in a `locks` folder beside the data for a few milliseconds. The operating system releases it when a process ends in any way. Different data folders do not affect
each other. An open screen does not refresh by itself; its next save of the same field is a conflict. Kept entries of a copy that is still running are left to it.

**Tested with real second processes:** four processes saving 240 changes to two files at the same time lost none; a save stops while another process holds the lock and works again after that
process is killed. Tested on macOS only. **Not covered:** RC.16 and earlier do not take turns, and other features' preference files still keep the last writer's version.

## 14. Privacy

The recovery file can contain employee names, like the placement file. It stays in the Windows user's local app data, outside the repository. It is not read by
Personal Sync, is not in diagnostics, and is forbidden in packages together with the lock files. It is **not encrypted**; it is protected only by the Windows account, like the other files. Tests use made-up names.

## 15. Compatibility

Unchanged: SQLite schema 18, Personal Sync envelope 1, draft 4, finalized snapshot 2, Placement, rules and roster files 1. No migration and nothing is rewritten at startup. RC.16 reads
the files and ignores the recovery and lock files; it treats the longer ids as ordinary text. The recovery format is new, version 1 and local.

## 16. Tests

| Area | New |
|---|---|
| Roster, location, id and rule logic (Application) | 18 |
| File statuses, kept entries, real processes, recovery file, package exclusion (Infrastructure) | 40 |
| Two screens over real files (19, all failing before) and restart recovery (15) (UI) | 34 |

The recovery and process tests cover behaviour that did not exist, so they could not run on the old code. Instead, switching recovery off made 13 of its 15 tests fail (the other two check
ordinary saving and closing without a recovery file), and removing the lock made 3 fail, including the lost changes between processes.

Three existing expectations were adapted, not loosened: a new location's id is checked against the new pattern instead of `custom-1`; the location round-trip test also expects locations missing from the saving
list to be kept; test stand-ins implement the new save methods.

## 17. Performance

macOS development computer, Release build, synthetic data, 200 dates and 40 people, view models over real files without layout, medians of 55, range over three runs. **Not Windows evidence.** "Before" is `87d03f1`.

| Action | Before | After |
|---|---|---|
| Type an assignment and save | 7.0–9.0 ms | 8.0–9.0 ms |
| Six assignments at once | 7.6–8.1 ms | 7.6–9.0 ms |
| Another date | 2.7–2.8 ms | 2.5–4.1 ms |
| Another week | 2.8–3.2 ms | 2.9–4.3 ms |
| Change a person's role | 3.0 ms | 3.0 ms |
| Rename a location | 10.1–10.6 ms | 9.6–13.8 ms |
| Change an operating rule | 11.0–12.1 ms | 6.0–10.5 ms |
| **Open Placement** | 11.1–11.4 ms | **15.8–17.9 ms** |
| Close with nothing unsaved | 0.01 ms | 0.01 ms |
| Keep an unsaved entry | – | 1.3 ms |
| Open with unsaved entries on 1 / 7 dates | – | 31 / 56 ms, once |

Opening Placement costs about 5 ms more, for one extra read that finds out whether the file is sound. A first version read each file's version separately and took 21–22 ms; that was
corrected. Application startup does not read any Placement file, so it was not timed separately. `tools/perf-benchmarks` has the two new commands.

## 18. Validation

| Partition | Passed |
|---|---|
| Domain / Application / Infrastructure / Documents | 517 / 1,634 / 1,608 / 730 |
| UI, shared run | 2,416 |
| Run-alone window classes: Operations Calendar / Phase 15E / Startup timing / Spell check / Math editor / Preview | 35 / 190 / 2 / 7 / 4 / 63 |
| **Total** | **7,206 passed, 0 failed, 0 skipped** (7,114 + 92 new) |

Repository guards 31 of 31. Full Release rebuild: 0 warnings, 0 errors; the benchmark and visual-fixture tools also build without warnings. Live website tests were not run.

## 19. Windows LOCALTEST package

| Item | Value |
|---|---|
| Label | `RC17-Phase43D2A-LOCALTEST` (new folder; includes Phases 43A to 43D1) |
| Built from | `b4629fd` (same source as `aeb12f9`), clean apart from the untracked Phase 38A audit document (not packaged) |
| Version shown in About | `0.1.0-rc.17-LOCALTEST.phase43d2a` (read back from the packaged binary) |
| ZIP | `artifacts/local-test/RC17-Phase43D2A-LOCALTEST/LOCAL-ONLY-RC17-Phase43D2A-LOCALTEST-win-x64.zip` |
| SHA-256 | `8a98698226fd382a89c22073043b18c85d2d0f60d36ebbf9d076309cc4a6c6a8` |
| Size | 77,576,531 bytes (74.0 MB), 308 files (165.1 MB uncompressed) |

Release-content validation passed for the folder and the ZIP. `RealReleaseZip` plus the guards: 32 passed. The file list is the same 308 names as the accepted 43D1 package: no
employee, placement, recovery, lock, database, draft or sync data, credential, key, Claude file or test tool. All 16,281 earlier artifact files are hash-identical. The source version stays
`0.1.0-rc.16`. Unsigned, local-only, not a release.

## 20. Windows acceptance checklist

Use the disposable Windows account and made-up names. No OneDrive is needed, and **nothing is shared between computers.** Please do not edit or damage files by hand.

**Roster** (Settings)
1. Add several people, also with the paste list.
2. Rename one.
3. Change one from Team Lead to Supervisor or back.
4. Deactivate one, then reactivate them.
5. In Placement, suggestions still work, and Admissions One still refuses a Team Lead.

**Locations and rules**

6. Add a location.
7. Rename it. Its colour stays the same after a restart (the app has no setting to choose a colour).
8. Move a location up or down.
9. Change an operating rule.
10. Existing assignments are still there.
11. Close and reopen the app: all of the above is kept.

**Placement**

12. Day and Week show the same names.
13. Clearing a name works and stays cleared after a restart.
14. Copy Picture in Placement shows the full names.
15. Morning Message: picture and formatting are as accepted.
16. The app starts and closes normally.

**Unsaved entry after a restart**

17. Type a **Team Lead's** name at Admissions One and close the app. Reopen it and go to Placement: the name is back with the reason, and it was not saved. Clear it and restart: it stays gone.

**Two copies**

18. Start the app twice and open the same date in both. Enter a name in different fields: after changing date and back, both copies show both names.
19. In both copies, change the **same** field to different names. The second copy asks. Close the second copy without choosing, start it again and go to Placement: the question is back. Try **Keep My Entry** or **Use Saved Value**.
20. Typing, moving between dates and opening Placement still feel quick.

### 20.1 Owner acceptance (2026-12-19, Phase 43D2B brief)

The owner confirmed: *"Phase 43D2A works. All 20 Windows acceptance checklist items passed."* This is an item-by-item result for the 20 items above. Narrator, scaling and
measured performance were not part of the list and were not reported.

## 21. Limitations

- Kept entries are settled when **Placement** is first opened. Until then, Morning Message shows the saved placement.
- If a not-allowed entry is one of several kept dates, the others open after a conflict is decided, when their date is visited, or at the next start.
- A field changed elsewhere and changed back is not noticed (43D1 §7).
- A date choice or rule change and the date itself are separate files: §8.
- Forced ending: §10.2. Older versions running beside this one: §13.
- Windows behaviour, speed and Narrator are not verified until the owner's check.

## 22. Requirements for Phase 43D2B

1. Received changes go through `ApplyEditAsync` and `ApplyLocationsEditAsync`, inside the same lock, as field changes that name the value they replace.
2. Never publish from, or receive into, a file whose status is not Missing or Valid; a damaged file is not "everything was deleted".
3. Never publish recovery or lock files, or an entry that is still unsaved or undecided.
4. A roster name conflict is two people until the owner decides; no automatic merge.
5. Ids made before this phase (`custom-1`) can mean different places on two computers. The first synchronization must ask, as in Phase 43C.
6. Field versions and clear records need their own store; the version 1 files cannot hold them.
7. An open screen must take in received values without disturbing typing (43D1 §14).

## 23. Deviations from the approved architecture

None in the design. Phase 43C did not plan for two copies of the app or for entries surviving a restart; both were added by this phase's brief. Phase 43D2 is split as the owner decided.

Remaining: **43D2B**, 43D3, 43D4, 43E. **Separate, blocks RC.17 publication:** repair of the existing Personal Sync defect, 43S1–43S3 (Phase 43C §18.2). Not changed here.

## 24. Product specification review

**Product specification:** Updated — `AGENT_BUILD_SPEC.md` §24A.8 (narrow saves of lists, unreadable files, kept entries, two copies), under the authorization in §1.

## 25. Architecture documentation review

**Architecture documentation:** Updated — `docs/architecture.md`, `docs/architecture/data-and-persistence.md`, `docs/architecture/desktop-ui.md` and `docs/architecture/personal-sync.md`. One registration was added (`IPlacementRecoveryStore`). Project dependencies, schemas, existing formats, retrieval, Personal Sync and PDF output are unchanged.
