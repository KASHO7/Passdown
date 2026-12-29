# Phase 43D2B1 — Windows publication compatibility

Status: **corrected and validated on the development computer; awaiting the owner's Windows revalidation.** Targets RC.17. Branch `feature/placement-insights`, last reported HEAD `3dc2a30`.
A focused correction of [Phase 43D2B](phase43d2b-placement-sync-engine.md), which is **not accepted**. The engine stays switched off.
On 2026-12-20 the owner authorized **developing** [Phase 43D3](phase43d3-placement-initial-sync-conflict-resolution.md) before testing this phase on Windows. That is not acceptance: both gates in §13 stay open, and Phase 43D4 needs them.

## 1. Owner's Windows results: 8 of 9, twice

Attempt 1, program in the folder of the Passdown program, exact output as reported:

```text
Synthetic names in a temporary folder. No app data, no OneDrive, no network.
PASS  1. publish and receive everything (1614 ms)
FAIL  2. replace a published file while another program is reading it: InvalidOperationException: expected Completed, found Interrupted
      while held: Interrupted, 0 published
PASS  3. a published file held open without sharing is retried (171 ms)
PASS  4. separate changes on two computers merge (170 ms)
PASS  5. the same field on two computers: lasting conflict, then a decision (303 ms)
PASS  6. a cleared name stays cleared when an old file arrives late (213 ms)
PASS  7. a half-arrived file is skipped, then used when complete (114 ms)
PASS  8. two processes over the same data lose nothing (1828 ms)
PASS  9. a pass killed at any moment is finished by the next (2672 ms)
1 of 9 checks FAILED.
```

Attempt 2, program in a separate folder: the same failure (Windows 10.0.26200, system Arm64, .NET 10.0.11; details in Phase 43D2B §28.1). The program's folder is not the cause.

The line "while held: Interrupted, 0 published" was printed by check **3**, before its own PASS line. It is the correct result there and not part of the failure.

## 2. What check 2 does

| Question | Answer |
|---|---|
| Reader | Another handle in the **same** process: `FileMode.Open`, `FileAccess.Read`, `FileShare.ReadWrite \| FileShare.Delete` |
| `FileShare.Delete` | Present; this is the most cooperative reader there is |
| Publishing | Temporary file in the same folder (same disk), flushed, then `File.Move(overwrite)`: `MoveFileEx` with *replace existing* on Windows |
| Which step failed | The replacement. The pass returned *Interrupted*, which comes only from a refused file operation. Publishing with no reader works (check 1) |
| Whose reader | The check's own, standing for a cloud client or virus scanner. No app-owned reader was involved |
| Old file / newer version | By the order of steps the old file stays whole and the newer version stays recorded. Check 2 stopped before showing it; check 3 showed on Windows that a later pass publishes |

## 3. Root cause

On macOS and Linux a name can be given to a new file whoever has the old one open. On Windows the ordinary replace also needs the old file to be *free*: sharing "delete" lets others ask for deletion, but does not free the name while the handle is open. The expected answer is *access denied* (5).

**Certainty.** The failing step and condition follow from the code and two identical Windows results. The **system error code has not been seen**, because the first check program did not print it. Nothing was reproduced on Windows during development. The new program prints the code.

**Arm64.** The check program is an x64 file (PE machine 8664), and the system is Arm64, so it runs emulated. Nothing suggests that this matters. It is not claimed either way until the native Arm64 build has run (§11).

## 4. Where the defect was

| | Finding |
|---|---|
| Production engine, 1 | It had no way to replace a file that a cooperative reader has open. Data was safe, but a busy cloud client could delay publishing again and again |
| Production engine, 2 | **Found by the new tests:** a refused file ended the pass, so the files after it were not tried. A file that stays blocked (for example read-only) would have kept all later months from being published |
| Check 2 | Its expectation was **right** and is unchanged. What was wrong was relying on a macOS run for it |
| Check program | Didn't print the error, the sharing mode or the process type, and printed a line of check 3 above its result |

## 5. Repair

1. `SharedFileReplace`: the ordinary replace first. Only after error 5 or 32, Windows is asked for its atomic rename with POSIX semantics (`SetFileInformationByHandle`, `FileRenameInfoEx`). If that is refused, the first error stands.
2. Each publication file is tried by itself. If any was refused, the pass still ends as *Interrupted*, never *Completed*.
3. The log has the exception type and system error code, never a name or path.

No destination is deleted or truncated first, no handle of another program is closed, and there is no waiting, delay or repeat loop. Only the engine uses the new replace step. Personal Sync, settings and everyday Placement saves replace files as before. Formats, versions, conflicts and the approved architecture are unchanged.

## 6. Readers

| Case | Windows (expected; the new check tests it) | macOS (run) |
|---|---|---|
| **A** shares reading, writing, deleting | Published at once; the reader finishes the whole old file; a new reader gets the whole new one | Same |
| **B** doesn't share deleting | *Interrupted*; old file whole; newer one pending; published by a pass after release | Not blocked: macOS has no such rule |
| **C** shares nothing | As B | As B (.NET keeps this rule when reading) |
| **D** the engine's own readers | One place opens publications: `ReadTextAsync`, sharing everything. It can't block a writer (case A). Nothing else in the app reads the folder | Same |

Local files are not opened with wider sharing than before. If another program blocks a *local* Placement file, the pass ends as *Interrupted* and the next one finishes it.

## 7. Atomic publication

A reader sees the old file or the new one, whole, at any moment. The new file is complete and flushed to disk before the one step that gives it the name. Not promised: one atomic step across several files.

## 8. Retry and acknowledgment

- What *should* be published is recorded before publishing. What *is* published is read from the folder in each pass. The record alone never counts as published.
- So a blocked file is found again after any number of passes, edits and restarts. Nothing has to remember to retry.
- *Completed* with `Published` counts only files really put in place.
- A computer still knows its own old file after more edits than the 20 publications it remembers (tested with 25).

## 9. Tests

`PlacementPublicationTests`, 11 tests. The names say what they are:

| Kind | Tests |
|---|---|
| **Real_** (real files, reader in another process where one is held) | Sharing reader; reader without delete sharing; exclusive reader; 40 replacements while the engine reads without pause |
| **Simulated_** (the replace step answers 5 or 32) | 25 edits and restarts while blocked, with a clear; setup, first or second month blocked; receiving and a conflict while blocked; process end while blocked |

The test for a reader without delete sharing states both expectations; on macOS it checks the macOS one. **No test is skipped, and none of this is Windows evidence.** Three tests from the first correction and the earlier regression test for a locked file are kept, as are the 111 / 222, convergence, stop and multi-process tests.

Before repair 2, two of the new tests failed. Three rules were then broken on purpose (refused counted as completed; old file deleted first; recorded counted as published); each was caught.

## 10. Validation

| Partition | Passed |
|---|---|
| Domain / Application / Documents | 517 / 1,634 / 730 |
| Infrastructure | 1,718 |
| UI, shared process / run alone | 2,416 / 301 |
| **Total** | **7,316 passed, 0 failed, 0 skipped** (7,302 + 14 new) |

Repository guards 31 of 31 (part of Infrastructure). Full Release rebuild: 0 warnings, 0 errors. Engine tests: 102.

Check program on macOS: 10 of 10. Live website tests were not run.

## 11. Check program, version 3

All nine checks are kept. Checks 2 and 3 now use a reader in **another process**, two blocked or free passes with a restart and a second edit between them, and then the release. Check 3 covers both blocked kinds. **Check 10 is new:** setup and one month blocked, another month free.

It prints the system, runtime, program and process type, disk format, the system's own answers for four kinds of readers, and for each reader its sharing, outcome, whether the old file is whole, whether the new one is pending and whether the retry worked. Error text has no personal folder. The exit code is 1 if any check fails.

| | x64 (required) | Arm64 (extra) |
|---|---|---|
| Path, under `artifacts/placement-sync-check/RC17-Phase43D2B1/` | `Carowinds.PlacementSyncCheck.exe` | `arm64/Carowinds.PlacementSyncCheck.exe` |
| Size | 86,781,513 bytes | 94,854,745 bytes |
| SHA-256 | `e0eb1cb463635bfbbd950e4d69b6754d62363ccbed8611c218811177f42df15a` | `1160fc2341c661c8be69faf3cee25d0dae51d024727f1b5e0c18e6f6c088da88` |

Built from `6879b43` (same source as `b22d83e`). The Phase 43D2B program is untouched; version 2 is kept in `version-2/`.

**Instructions**

1. Copy the x64 program to any folder on the Windows computer and run it. It is unsigned, so Windows may ask.
2. Send back the whole text. Expected: ten PASS lines and the last line `All 10 checks passed.`
3. On Arm64 Windows, please also run the Arm64 program and send its text. It only answers the question in §3.

Expected Windows lines that matter (times differ; the first two are from "Replacing a file…"):

```text
  reader shares everything: ordinary replace refused, error 5 (…); POSIX rename works
  reader doesn't share deleting: ordinary replace refused, …; POSIX rename refused, …
PASS  2. replace a published file while another program is reading it
         check 2: pass while it is open: Completed, 1 published
         check 2: the other program read the whole previous file: yes; …
PASS  3. a published file held open without sharing is retried
         check 3: pass while it is open: Interrupted, 0 published        (both kinds)
         check 3: …; the folder has the previous file, whole: yes; newer one still pending: yes
         check 3: pass after it was closed: Completed, 1 published; still pending: no
PASS  10. one blocked file does not hold back the others
All 10 checks passed.
```

"Interrupted" inside check 3 and check 10 is correct. If "POSIX rename" is refused for the reader that shares everything, check 2 fails again and the error code decides what is next.

## 12. Application package

| Item | Value |
|---|---|
| Label | `RC17-Phase43D2B1-LOCALTEST` |
| Built from | `6879b43` (same source as `b22d83e`), clean apart from the untracked Phase 38A audit document (not packaged) |
| Version shown in About | `0.1.0-rc.17-LOCALTEST.phase43d2b1` (read back from the packaged binaries) |
| ZIP | `artifacts/local-test/RC17-Phase43D2B1-LOCALTEST/LOCAL-ONLY-RC17-Phase43D2B1-LOCALTEST-win-x64.zip` |
| SHA-256 | `f2cb5d1363f782eb9d11ec9686614610f95c0021d0a19cfec1e8e06cddec0ed8` |
| Size | 77,807,319 bytes (74.2 MB), 308 files (165.6 MB uncompressed) |

Content validation passed for the folder and the ZIP; `RealReleaseZip` plus the guards: 32 passed. The file names are the same 308 as in the Phase 43D2B package: no employee, recovery, identity, publication or database file, credential, key, Claude file or check program.

**Same label and version as an earlier build of this day** (`40fae6fe…abad`, before repair 2). That one is kept with its contents unchanged in `artifacts/local-test/RC17-Phase43D2B1-LOCALTEST-superseded/`; tell them apart by the SHA-256. All 17,983 earlier artifact files have unchanged contents.
Unsigned, local-only, not a release.

## 13. Windows acceptance: two gates, both open

| Gate | What | State |
|---|---|---|
| **A** Engine | §11: all 10 checks pass | Not yet run |
| **B** Ordinary application | The 12 items of Phase 43D2B §29 with the package in §12 | Not yet reported |

Gate B does not test synchronization. Phase 43D3 did not change the programs or the package above, nor the replace step they test. Validation with a real OneDrive stays in Phase 43E.

## 14. Limitations

- The correction has not run on Windows.
- A program that never shares deleting and never closes the file delays that file for as long. The pass says *Interrupted* each time; how to show it is for Phase 43D4.
- The rename with POSIX semantics needs NTFS and a current Windows. Elsewhere, behaviour is as before the correction.
- When passes run again is for Phase 43D4. The engine itself does not wait or repeat.
- The repair of existing Personal Sync (43S1–43S3) is separate, not started, and blocks RC.17 publication.

**Product specification:** Reviewed — no changes required. No product behaviour changed; the engine is not available in the app.

**Architecture documentation:** Updated — `docs/architecture/personal-sync.md`. No dependency, registration, schema, format or existing save path changed.
