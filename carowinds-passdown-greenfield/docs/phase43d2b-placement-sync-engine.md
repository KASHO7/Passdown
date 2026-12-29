# Phase 43D2B — Admissions Placement synchronization engine

Status: **implemented; not accepted. The first two Windows engine runs failed one of nine checks (§28.1). The correction is [Phase 43D2B1](phase43d2b1-windows-publication-compatibility.md), awaiting a Windows run.** Targets RC.17. Branch `feature/placement-insights`, starting
HEAD `6c503fa`. **The engine is in the source but switched off: nothing in the app registers or calls it, so nothing is synchronized.**

## 1. Owner authorization and Phase 43D2A acceptance

- 2026-12-19, the owner: *"Phase 43D2A works. All 20 Windows acceptance checklist items passed. Proceed with Phase 43D2B Placement synchronization engine."* Recorded in
  [Phase 43D2A](phase43d2a-placement-storage-safety.md) §20.1 (20 of 20 items).
- The brief authorizes the engine and its contracts. It does not authorize live synchronization, settings, screens or the owner's OneDrive.

## 2. Result in short

- Two or three simulated computers exchange dates, roster, locations and rules and end with the same data, in any order of arrival.
- Two independent choices for one field are **always** a lasting question, never a silent winner. The 111 / 222 case that existing Personal Sync loses (Phase 43C §3.4) passes in six variants.
- A cleared name stays cleared. A damaged, partial, missing or newer file is never taken for "empty".
- A stop at any step is finished by the next pass.
- Building the Windows check program found one real defect (§24); it is fixed and tested.

## 3. Architecture compliance

The design of [Phase 43C](phase43c-placement-personal-sync-architecture.md) §7–§9 and §15 is implemented as approved. Additions within it are in §31. No stop condition of the brief was met.

| Piece | Where |
|---|---|
| Versions, fields, merge, conflicts, decisions, plan (pure) | `Application/Placement/Sync/PlacementSyncVersion.cs`, `PlacementSyncField.cs`, `PlacementSyncRecords.cs`, `PlacementSyncConflict.cs` |
| Field names and valid values | `PlacementSyncKeys.cs` |
| Local files ↔ fields | `PlacementSyncLocal.cs` |
| Published and local state formats | `PlacementSyncFile.cs`, `PlacementSyncState.cs` |
| Contracts | `PlacementSyncEngineContracts.cs` |
| Files, locks, order of steps | `Infrastructure/Placement/PlacementSyncEngine.cs` |

`The_app_neither_registers_nor_uses_the_engine` fails if any other source file mentions it.

## 4. Device identity

- A random reference (32 hexadecimal digits) in `placement-sync-state/computer.json` in local app data. It says nothing about the computer or the person, is separate from `device-id.txt`, is never taken from
  a received file, and is forbidden in packages.
- **Copied or restored profiles.** Two writers with one reference would reuse edit numbers. The engine remembers its last 20 publications per file. If a file under its reference is not one of those, or any file mentions a
  higher number of its own than it has given out, it takes a **new reference**, merges nothing, and needs a new comparison (Phase 43C §15.2). Tested with both the copy and the original noticing first.
- Remaining case: a copy that never reaches the same folder is not noticed, and does no harm there.

## 5. Publication ownership and layout

`Carowinds Operations Sync/admissions-placement/<reference>/setup.json` and `<yyyy-MM>.json`, as approved. A computer writes only its own subfolder and never changes or deletes another's. It publishes everything it knows, including
what it received. If its own files disappear it publishes them again; if another's disappear, nothing is deleted. Every write is temporary file, flush to disk, rename.

**"Published" means written to the folder on this computer.** It is never treated as received by anyone.

## 6. Format

`"Format": "carowinds-admissions-placement"`, `"FormatVersion": 1`. Not a `SyncEnvelope`; Personal Sync formats, the manifest, the local Placement files and the database are unchanged.

| Entry | Meaning |
|---|---|
| `Publication` | SHA-256 of the rest of the text: identity of the publication, and proof that it arrived whole. **Not a signature** |
| `Computer`, `Part`, `Edits` | Owner, month or `setup`, and the owner's latest edit number in the file |
| `Dates` or `Setup` | One entry per field: `Value`, `Seen`, sometimes `With` (§13). Competing values are a list |

The same contents always give the same text. A newer `FormatVersion` is left untouched and reported. A field this version does not know is kept and passed on.

## 7. Field versions

`Seen` gives, per computer, the number of its latest edit the value takes into account. Comparing two gives *newer*, *older or repeated*, *same choice* or *conflict*. Numbers only go up, are saved before anything that uses them is
published, and survive a restart. No clock, file time or arrival order is used. There is no log of operations: one entry per field, plus one per open competing value.

A received value counts as seen **only after it was written into the local file, or its conflict was shown** (`MarkShownAsync`). Values nobody chose (the shipped locations and first rules) have an empty version, so any real choice goes before them.

## 8. Finding local edits, and the crash window

Nothing was added to the editors. Each pass compares the saved files with what this computer last had on record; a difference is an edit. So typing, Copy week, Copy from previous date, import, roster, locations, rules and edits by RC.16
are all found, and typing, failed saves and undecided entries are not, because they are not in the files.

If the app stops between a save and the next pass, the difference is still there. If it stops between writing a received value and recording that, the value equals a known one and is recognized (§20).

## 9. Assignments

Open, Close, Closed and each Breaker / Float slot of each date are separate fields. Different ones merge; the same value twice is agreement; different values are a conflict, and each computer keeps its own on screen meanwhile.

## 10. Roster

Name, role and active are separate fields of one id. Two people who end up with one name are a question: **one person or two**. Nothing is matched by similarity. "Two people" gives one a new name. "One person" keeps the lower id; a different
role or status then becomes an ordinary question. If the other entry was changed elsewhere without knowing the answer, it comes back instead of losing the change. Saved dates keep their text.

## 11. Locations

Name, hidden, colour and order. Ids like `custom-1` mean different things on different computers, so they are shared as `custom-1-<reference>` through a local table; local files and dates are not rewritten. A same-named place
can be accepted as one in the first comparison. Order and colour changed on both are decided the same way everywhere (decision D4). No place is ever lost from the order.

## 12. Rules

A location's whole rule history is one field, so two rules are never mixed. A choice for one date is one field. Date ranges have their own ids and are added or removed; overlapping ones are both kept.

## 13. Clearing, and Closed with names

An empty value with a version is an intentional clear. It is never removed by age. Cleared here and changed there independently is a conflict.

**Closed on one computer, names changed on another** is a question although the fields differ. To recognize it, a Closed choice records the names it was made with, and a name entered for a closed location records that (`With`). Decisions: closed, names, or both.

## 14. Order across files

Received values are written in the order locations, rules, roster, dates. **There is no atomicity across the three files.** Possible intermediate states, each ended by the same or the next pass: a new location with no rule (manual) or no names yet.

A name, rule, choice or range for a location that has not arrived **waits** in the records. No placeholder is made, nothing is discarded, and waiting causes no writes. Tested across a restart.

## 15. Conflicts

A conflict follows from the records, so it survives restarts, is never listed twice, and has the same id and token on every computer. It has the field, every competing value (a clear included), versions, the computers that chose each, which one is shown here, and whether it was shown to the user.

## 16. Decisions

`GetConflictsAsync`, `MarkShownAsync`, `DecideAsync`. A decision is a new value that takes all choices into account, so it settles the conflict everywhere and older files cannot undo it. A decision on choices that changed meanwhile is refused. Two
different decisions on two computers are a new conflict. Nothing decides a real conflict by itself.

## 17. Unsaved entries

| State | Treatment |
|---|---|
| Saved locally | Published |
| Being typed, failed, undecided, or kept in a recovery file | Never published. A received value for that field waits |
| Saved between the engine's reading and writing | Kept: every write names the value it replaces, inside the file's lock |
| Open conflict | This computer's value stays |

`IPlacementSyncPendingEntries` is the contract for the future live refresh. The result lists the changed fields.

## 18. First comparison

`CompareAsync` changes nothing and returns counts (equal, only here, only there, names added to existing dates), conflicts, same-named places and unusable files. Until `JoinAsync` gets the token of exactly that comparison, `SyncAsync` refuses. Blanks from before syncing are not
deletions. **The backup and the screens are Phase 43D3.**

A pass that would clear or replace names on more than 20 dates, in either direction, stops before doing anything and needs a confirmation of exactly that change.

## 19. Strict reading

Missing, Valid, Incomplete, Malformed, Unsupported version, Invalid computer, Invalid version, Duplicate field, Invalid value, Too large, Inaccessible. Every part of a file must be understood or none is used. It is left as it is, not marked as read, and tried again. An unknown location is not
an error; its values wait (§14). Limits: 16 MiB per file, 64 computers, 1,200 files each. Ids are never used as file names.

If a **local** file is unreadable, or is gone though it existed, the pass stops and publishes nothing.

## 20. Recovery

Order of a pass: read local files → number edits → read others and merge → save number and intended publications → save records → local files → save records → publish → save progress.

| Stop | Next pass |
|---|---|
| Before the records are saved | Finds everything again |
| After that, before or between local files | Writes what is missing |
| Local files written, not recorded | Recognizes the values |
| During a publication | The old file is intact; publishes again and removes the temporary file |
| During a decision | Either the whole conflict or the whole decision |

Tested at nine steps and during six writes, and with processes killed at arbitrary moments. A lost or damaged records file is kept aside and rebuilt from this computer's own published file. A lost `computer.json` means a new reference and a new comparison.

## 21. Several copies of the app

Lock order: pass lock, then one local file at a time (the Phase 43D2A locks). Saves take only their file's lock, so neither can block the other for good. A second pass reports *Busy*. Another data folder has its own locks. **RC.16 does not take turns**: do not run RC.16 and RC.17 at the same time on the same Windows account.

## 22. RC.16 and existing Personal Sync

Local files keep their version 1 shape, and an edit by RC.16 is found later. Existing Personal Sync and the new folder were run side by side: neither touched or reported the other's files. Existing Personal Sync has no change except a new path helper.

## 23. Privacy

Published files contain readable names and roles. **They are not encrypted.** They never contain recovery entries, pictures, preferences, computer or user names, paths or credentials. Logs have counts and states only. No network code, service, telemetry or dependency was added. The opt-in stays required and is not built yet.

## 24. Tests

91 engine tests with the real engine, stores and files; each simulated computer has **its own copy** of the folder, so late, repeated, partial, reordered and missing delivery are real situations. Plus one Personal Sync test and seven package rules.

- 400 generated histories on 2 to 4 computers with random edits, deliveries and decisions: all agree at the end, and no choice disappears unless a later one knew it.
- Breaking a rule on purpose must fail: nine rules were broken, one at a time, and all nine were caught (1 to 26 failures each).
- **Defect found** by the first run of the Windows check program: if this computer's own published file was in use during a pass, the newer version was recorded as done and never published. Fixed; regression test added.

The three expectations adapted in Phase 43D2A were reviewed. Their purpose is intact: the id test still checks a new, unique id; the round-trip test still checks content and order, and also that unlisted locations are kept; the stand-ins apply the real edit rules.

**What must be the same everywhere:** the records and, with nothing open, the local files. **What may differ:** the value shown while a conflict is open, values waiting for a location or an unsaved entry, and the id of an old-style location.

## 25. Full validation

| Partition | Passed |
|---|---|
| Domain | 517 |
| Application | 1,634 |
| Infrastructure | 1,707 |
| Documents | 730 |
| UI, shared process | 2,416 |
| UI, run alone (real windows) | 301 (35 + 190 + 2 + 7 + 4 + 63) |
| **Total** | **7,305 passed, 0 failed, 0 skipped** (7,206 + 99 new; run again after the correction in §28.1) |

Repository guards 31 of 31. Full Release rebuild: 0 warnings, 0 errors. All earlier Placement, roster, recovery, Morning Message and Personal Sync tests pass unmodified. Live website tests were not run.

## 26. Performance and size

macOS development computer, Release build, synthetic data (11 locations and 4 slots filled on every date), medians. **Not Windows evidence.** The app does not run any of this.

| | 1 date | 42 dates | 200 dates | 1,000 dates |
|---|---|---|---|---|
| Compare | 1 ms | 10 ms | 20–24 ms | 82–84 ms |
| First publication | 42 ms | 61 ms | 132 ms | 488 ms |
| First receipt | 35 ms | 76 ms | 176 ms | 687 ms |
| Pass, nothing new | 1 ms | 18 ms | 26 ms | 119 ms |
| Pass after one edit | 11 ms | 30 ms | 42 ms | 155 ms |
| Pass that finds a conflict | 21 ms | 28 ms | 46 ms | 133 ms |
| Rebuild lost setup records | 8 ms | 19 ms | 47 ms | 226 ms |
| Published / records | 9 / 15 KB | 154 / 213 KB | 690 / 943 KB | 3.4 / 4.6 MB |

Saving in the app is unchanged: editors do no extra work. One edit rewrites one month. A pass uses the processor for most of this time, so Phase 43D4 must run it in the background.

## 27. Package

| Item | Value |
|---|---|
| Label | `RC17-Phase43D2B-LOCALTEST` (new folder; includes Phases 43A to 43D2A) |
| Built from | `c301ffe` (same source as `4da6182`), clean apart from the untracked Phase 38A audit document (not packaged) |
| Version shown in About | `0.1.0-rc.17-LOCALTEST.phase43d2b` (read back from the packaged binaries) |
| ZIP | `artifacts/local-test/RC17-Phase43D2B-LOCALTEST/LOCAL-ONLY-RC17-Phase43D2B-LOCALTEST-win-x64.zip` |
| SHA-256 | `0042fbfa55c51d3586b3bec2b5323d9f49cfa3735d8deaff1dab669ae93ee954` |
| Size | 77,800,683 bytes (74.2 MB), 308 files (165.6 MB uncompressed) |

Release-content validation passed. `RealReleaseZip` plus the guards: 32 passed. The file list is the same 308 names as the 43D2A package, so it has no employee, recovery, sync, identity or database file, credential, key, Claude file or test tool. The engine's
code is inside the two libraries, unused. All 16,847 earlier artifact files are hash-identical. Unsigned, local-only, not a release.

The separate check program (§28) has SHA-256 `6530e666638d8617abfe4b8128ffeb2d379cb5245236be86177c592a43d81de7`. It was run on macOS (all 9 checks passed), not on Windows.

### 27.1 Package after the first part of the correction

**Replaced by the package in [Phase 43D2B1](phase43d2b1-windows-publication-compatibility.md) §12.** It was kept, in `artifacts/local-test/RC17-Phase43D2B1-LOCALTEST-superseded/`.

| Item | Value |
|---|---|
| Label | `RC17-Phase43D2B1-LOCALTEST` (new folder; the one above is kept) |
| Built from | `5392a52` (same source as `6cbef73`; a later commit only removes one trailing space) |
| Version shown in About | `0.1.0-rc.17-LOCALTEST.phase43d2b1` |
| ZIP | `artifacts/local-test/RC17-Phase43D2B1-LOCALTEST/LOCAL-ONLY-RC17-Phase43D2B1-LOCALTEST-win-x64.zip` |
| SHA-256 | `40fae6fef27f63acf1e174fd393ba9c1e65f3b91183d663a5639d5ab8785abad` |
| Size | 77,806,389 bytes (74.2 MB), 308 files, the same names as before |

Content validation passed; `RealReleaseZip` plus the guards: 32 passed; all 17,415 earlier artifact files are hash-identical. Check programs, version 2, not in the package: x64 `df3de6d1d19427d242263939f6007189bfd4706759a0a281551ddc629bdecb99`, Arm64 `018d782dbfb97cf057366bd6e7ad58f663dfa1161d078d5d88d534d3e1bae617`.

## 28. Windows check of the engine

Separate from the app and from the checklist below. `tools/placement-sync-check` is a developer program, **not in the application package** (the package rules forbid it). It uses the real engine in a new temporary folder with made-up names; no OneDrive, network or app data.

**Use version 2 (§28.2).** Version 1 was used for the runs in §28.1:

1. Copy `Carowinds.PlacementSyncCheck.exe` from `artifacts/placement-sync-check/RC17-Phase43D2B/` to the Windows computer and run it. It is unsigned, so Windows may ask first.
2. It runs for a few seconds and prints nine PASS or FAIL lines: publish and receive; replace a file that is being read; a locked file; merge; conflict and decision with a restart; clearing with a late file; a partial file; two processes; killed processes.
3. Expected last line: **All 9 checks passed.** Send back the text of the window.

This checks Windows files and processes. It says nothing about OneDrive, which needs its own authorized check with a test folder (43E).

### 28.1 Owner's Windows runs of the first check program (2026-12-20): 8 of 9, twice

| | Attempt 1 | Attempt 2 |
|---|---|---|
| Where the program was | In the folder of the Passdown program | In a separate folder |
| Result | Check 2 failed | The same failure; **8 of 9 passed** |

Both: Windows 10.0.26200, architecture printed as Arm64, .NET 10.0.11, made-up names, temporary folders, no OneDrive, network or app data. The program's folder is therefore not the explanation.

Attempt 2 in detail: 1 PASS (1682 ms); **2 FAIL, `InvalidOperationException: expected Completed, found Interrupted`**; 3 PASS (165 ms); 4 PASS (175 ms); 5 PASS (311 ms); 6 PASS (226 ms); 7 PASS (109 ms); 8 PASS (1765 ms); 9 PASS (2687 ms).
The line "while held: Interrupted, 0 published" printed under check 2 belongs to check 3, which locks a file on purpose; it is the expected result there. The new version prints such lines with their check number.

**Established**

- The engine could not replace its published file while another handle had it open for reading, although that handle shared reading, writing and deleting. The pass stopped with *Interrupted*; nothing was called published.
- The engine replaced the file with `File.Move(overwrite)`, which is `MoveFileEx` on Windows. macOS allows this with readers, so no test on the development computer could show it.
- The check program is an x64 file (PE machine 8664, read from the file). The first version printed the architecture of the *system*, not of the process. An x64 program on Arm64 Windows runs emulated.
- No data was at risk: the old file stays whole and the edit stays in the records. Check 3 shows on Windows that a pass that could not write publishes later.

**Not established until the next Windows run**

- The system's error code. The first version did not print it. *Access denied* (5) is expected from how `MoveFileEx` treats a target that is open.
- Whether emulation matters. There is no sign of it, and it is **not** assumed to be the cause. The same check is also built as a native Arm64 program to decide this.

**Correction.** When the ordinary replace is refused with error 5 or 32, the engine asks Windows for its atomic rename with POSIX semantics (`SetFileInformationByHandle`, `FileRenameInfoEx`): the new file takes the name at once and the reader keeps the whole old one. It is still one atomic step; nothing is deleted first. A reader that
does not share deleting, a read-only file, missing permission or an unsupported disk stay refused: *Interrupted*, and a later pass publishes. The log now has the system's error code. Only the engine uses it (`SharedFileReplace`); Personal Sync, settings
and everyday Placement saves replace files exactly as before. The engine's own writes of received values go through those everyday saves, so a local file being read by another program can still end a pass with *Interrupted*; the next pass finishes it.

Check 2 was **not loosened**. It still needs the pass to complete while the reader has the file open, and now also that the reader gets the whole old contents.

### 28.2 Next Windows run

**Replaced by version 3 of the check, with ten checks:** [Phase 43D2B1](phase43d2b1-windows-publication-compatibility.md) §11. The steps below were for version 2, now kept in `artifacts/placement-sync-check/RC17-Phase43D2B1/version-2/`.

1. Copy both programs from `artifacts/placement-sync-check/RC17-Phase43D2B1/` to any folder: `x64\Carowinds.PlacementSyncCheck.exe` and `arm64\Carowinds.PlacementSyncCheck.exe`. The Arm64 one starts only on Arm64 Windows.
2. Run each and send back the whole text of both windows. It starts with "version 2" and shows the system, the program, how the process runs, the disk format and what Windows answers for four kinds of readers.
3. Expected for both: **All 9 checks passed.**

| Seen in the text | Meaning |
|---|---|
| Both programs show the same errors in the four reader lines | Emulation is not the cause |
| "reader shares everything": ordinary replace refused, POSIX rename works | The cause and the correction are confirmed |
| "reader shares everything": POSIX rename refused too | The correction is not enough on this computer; the error code decides what is next |

## 29. Ordinary Windows checklist

Use the disposable Windows account and made-up names. This checks that the app is unchanged. **It does not test synchronization.**

1. About shows `0.1.0-rc.17-LOCALTEST.phase43d2b1` (the package in Phase 43D2B1 §12).
2. Enter, change and clear names in Day and Week; they are right after a restart.
3. Roster: add, rename, change role, deactivate.
4. Add a location, rename it, move it.
5. Change an operating rule; use Open / Closed for this date and a date range.
6. Name suggestions work with the keyboard and the mouse.
7. Admissions One still refuses a Team Lead, and the entry is back after a restart.
8. Copy Picture shows the full names.
9. Morning Message has the right picture and formatting.
10. Settings → Personal Sync looks as before, with **no** Placement option anywhere.
11. After using Placement there is no `admissions-placement` folder in the sync folder and no `placement-sync-state` folder in the app's local data.
12. The app starts and closes normally.

## 30. Limitations

- On Windows, the first version of the engine passed 8 of 9 checks (§28.1); the corrected one has not run there yet. Nothing was tested with OneDrive; delivery was simulated.
- Changing to a *different* folder is not recognized by the engine; Phase 43D3 must ask and back up. (Done in [Phase 43D3](phase43d3-placement-initial-sync-conflict-resolution.md) §5.)
- Two computers that join at the same time, each with its own location of one name, keep both. The comparison proposes them only before joining.
- A closed location whose name is replaced elsewhere by the very same text is not asked about.
- Records of every date are kept for good, about 3.4 MB for 1,000 full dates per computer.
- An id that can't be shared (over 120 characters, or with a space or slash) stays local.

## 31. Deviations from the approved architecture

No change of design. Details decided while building:

| Detail | Reason |
|---|---|
| `Publication`, `Part`, `Edits` in the file | Recognize partial files and shared references |
| `With` on Closed and names | The approved Closed-vs-names rule can't be recognized from two separate versions |
| `person/<id>/same-as` | Held the owner's "one person" answer. No longer written and without effect since [Phase 43D3A](phase43d3a-placement-architecture-conformance-corrections.md); `place/<id>/same-as` was added there for combined locations |
| The engine is not called by `PersonalSyncService` | The brief keeps it unreachable |
| Received values use the same locks and "only if it still has that value" rule as `ApplyEditAsync`, in one write per file | One write instead of hundreds |
| A second atomic way to replace a file on Windows (§28.1) | The first one is refused while another program reads the file |

## 32. Requirements for Phase 43D3

1. Show the comparison; nothing happens on Cancel.
2. Write the backup of the local files **before** `JoinAsync`, before joining another folder and before a bulk choice. Keep five. No backup, no joining. Restore stops synchronization first and then compares again.
3. Accepting same-named places, and one person or two.
4. A review screen over `GetConflictsAsync`; call `MarkShownAsync` only for conflicts really shown; handle *Stale*. **Decide later** leaves them open.
5. Screens for *Many dates*, *Local file missing*, *New reference* and *Update needed*.
6. Remember which folder was joined.

## 33. Requirements for Phase 43D4

1. The opt-in in its own file, off by default, with the notice that names are readable in the folder.
2. Sync Now, status wording that never claims another computer has received something, scheduling, and passes off the interface thread.
3. Provide `IPlacementSyncPendingEntries` and refresh only `ChangedFields`, without disturbing a focused field; Day, Week, Overview, roster, locations and rules.
4. Publish at close for at most two seconds.
5. Register the engine, tell `SyncTempFileCleaner` nothing (the engine cleans its own folder), and replace the test that keeps it unused.
6. **Proposed, not implemented:** when an unsaved, recovered or undecided entry makes the Morning Message picture differ from what is on screen in Placement, one quiet line beside the picture: "Placement has changes that aren't saved for this date."

## 34. Remaining work

43D3 (first synchronization and conflict resolution) is next, then 43D4 and 43E. **Separate, blocks RC.17 publication:** repair of existing Personal Sync, 43S1–43S3 ([Phase 43C](phase43c-placement-personal-sync-architecture.md) §18.2). Not started, not changed here.

**Product specification:** Updated — `AGENT_BUILD_SPEC.md` §24A.8 (acceptance status of Phase 43D2A) and §24A.9 (the engine exists and is switched off; nothing is synchronized). No product behaviour changed.

**Architecture documentation:** Updated — `docs/architecture.md`, `docs/architecture/data-and-persistence.md`, `docs/architecture/desktop-ui.md` and `docs/architecture/personal-sync.md`. No registration, dependency, schema or existing format changed.
