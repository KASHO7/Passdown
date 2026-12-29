# Phase 43S2 — Personal Sync lost edits: repair

Status: **implemented and tested automatically on a Mac; contained in the 43S3 package, which the owner accepted on Windows 2026-12-21, but Personal Sync itself was not part of those checks. Not tried on a real OneDrive; both are in the [43E procedure](windows-acceptance-phase43e.md).** Branch `feature/placement-insights`, reviewed source baseline `318c9ba` plus this change set. Not pushed, merged, tagged, signed or published.

Approved by the owner on 2026-12-21, as recommended in [Phase 43S1](phase43s1-personal-sync-repair-architecture.md) §6: (1) one optional field in the shared files; (2) the updated computer asks while the other one is still on RC.16, and both are updated together; (3) closing or updating waits at most 2 seconds for Personal Sync.

Records: Passdown drafts, notes, monthly Early Ride Time (ERT), ERT date overrides, and their deletions. Finalized History, official price history and Placement Sync are unchanged.

## 1. What changed

| Loss found in 43S1 | Now |
|---|---|
| L1: both computers published before the files were exchanged | A file replaces the version held here only if it was made from it. Otherwise it is a conflict in the existing conflict screen. |
| L2: publishing over a file that wasn't taken in, couldn't be read, or came from a newer version | The file is left alone and the edit waits. Settings names the file and tries again. |
| L3, L4: a revision number used twice | Numbers only go up: after receiving, after a folder change, and for a save made while publishing. |
| L5: the folder went back to an older file | The newer version is sent again, once. |
| Closing waited without a limit; updating didn't stop Personal Sync | Both stop it, for at most 2 seconds, beside Placement Sync. |

## 2. How it works

- **`SyncEnvelope.Includes`** (optional): for each computer id, the highest revision this version was made from. `SyncSchemaVersion` stays 1; SQLite schema 18 and the folder layout stay.
- **`SyncVersions`** (Application, pure): the rule for receiving, the numbering and the state after receiving. **`SyncRecordPublisher`** (Infrastructure): the only way one of these records gets into the folder, for passes and for conflict decisions. It reads the file it is about to replace first.
- **`SyncEntityState.SyncedRevision`** is now the number under which this computer *published* the version it holds, and **0 when it received that version** (`LastRemoteDeviceId`/`LastRemoteRevision` then name it). This is simpler than the wording in the 43S1 plan, with the same effect. RC.16 doesn't use the column for a decision. A row written by RC.16 after receiving is corrected when the same file is seen again; if a newer file arrives first, there can be one needless question.
- **Decisions.** "Keep this computer's version" says which version was reviewed. A still newer file isn't included, so its author is asked. A file that is damaged or from a newer app version isn't replaced by a decision either.
- **Counting a change** is one atomic database statement. Writing a file and recording it isn't cancelled halfway.
- **Stopping** (`PersonalSyncCoordinator.StopAsync`): no new pass, follow-up or retry; the running pass is cancelled between records, whatever started it. Unsent edits are already saved on the computer and go out at the next start.

## 3. Limits

- **A computer on RC.16 can still lose its own edits.** It can't be repaired from outside. Required RC.17 release note: *"Update all computers that use Personal Sync at the same time. Until the last one is updated, edits made on an older one can still be lost, and updated ones may ask more often."*
- **A damaged file is no longer overwritten**, so that record waits until an earlier version of the file is restored. Before, the next edit replaced it, together with whatever it held.
- Between reading the old file and writing the new one there is a very small gap, because no lock spans two computers. The new file then doesn't list the other version, so the other computer asks.
- After trying another folder, numbers used before can be unknown if the file in the folder comes from RC.16.
- With three or more computers, there can be an occasional needless question.

## 4. Tests

All `Defect_…` tests of 43S1 now expect the edit to be kept; none was removed. `Phase43S1LostEditTests`: every loss for the affected record types, both decisions, removals, RC.16-style files and rows, a damaged file, and random schedules with the real service for 2 to 4 computers. With the old receiving rule put back temporarily, 18 of the then 38 cases failed, 7 of the 8 random schedules among them.

Three older `SyncReconciliationTests` were adapted and are reported here, because they described the old rule: two rows now say "received" (`SyncedRevision = 0`), and in the third a third computer's file must list the version it replaces. A file that doesn't would have been the loss.

**With the real RC.16 code** (built from the tag in a scratch copy, one draft, two databases, copied files): RC.16 reads files with the new field; the new version reads RC.16's; an RC.16 edit made after a newer one leads to a question; the computer can go back to RC.16 with the same database and keep syncing; after updating again no question is asked.

**Results (2026-12-21, on a Mac):** Release build 0 warnings, 0 errors. All deterministic tests: 7,867 passed, 0 failed, 0 skipped (7,839 before; 28 more). Repository guards: 31 of 31.

## 5. Not done here

43S3 (Personal Sync and Placement Sync together, both ways of ending) followed on 2026-12-21: [Phase 43S3](phase43s3-integrated-sync-validation.md). 43E is not started. No package was built.

**Product specification:** Updated — §16.4 and §16.7 (owner decisions of 2026-12-21), and the reference in §24A.

**Architecture documentation:** Updated — `docs/architecture/personal-sync.md`, `docs/architecture/application-lifecycle.md`, a dated note in `docs/personal-sync-architecture.md` §16C.1. No new dependency; existing service registrations and lifetimes are unchanged.
