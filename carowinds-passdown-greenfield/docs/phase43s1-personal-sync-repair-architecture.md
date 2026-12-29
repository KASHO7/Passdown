# Phase 43S1 — Personal Sync lost edits: reproduction and repair plan

Status: **plan approved by the owner on 2026-12-21, all three recommendations of §6; implemented in [Phase 43S2](phase43s2-personal-sync-lost-edit-repair.md).** The text below is the plan as it was approved; 43S2 §2 records one simplification (the meaning of `SyncedRevision`). Branch `feature/placement-insights`, reviewed source baseline `6e6b40e`. This phase changed tests and documentation only; nothing under `src/` changed. Nothing is pushed, merged, tagged, signed or published.

Records affected: Passdown drafts, notes, monthly Early Ride Time (ERT) and ERT date overrides. Not affected: finalized History (never replaced once stored), official price history (one file per computer) and Placement Sync (own files, a version per field).

## 1. What was reproduced

Two simulated computers, each with its own SQLite database and its own copy of the folder; copying a file stands in for the cloud client. Real `PersonalSyncService`, synthetic records. **Nothing was tried on a real OneDrive or on Windows.**

Tests: `Infrastructure.Tests/PersonalSync/Phase43S1LostEditTests` (21 cases) and two in `PersonalSyncCoordinatorTests`. A test named `Defect_…` passes *because* the edit is lost. Its comment names the outcome 43S2 must make it expect. They document wrong behaviour and are not requirements.

| # | What happens | Result today | Found |
|---|---|---|---|
| L1 | Both computers publish the same record before the files are exchanged | The later file replaces the other edit; no conflict. All four record types, and an ERT removal against an edit | 43C §3.4 |
| L2 | A file can't be read, comes from a newer version, or arrives during the pass; the same pass then publishes over it | The other edit disappears from both computers; no conflict | 43S1 |
| L3 | An edit is saved while its record is being published, or a pass runs between the save and its count | It goes out under a revision number the other computer has seen, and is ignored there. The next edit there then replaces it | 43S1 |
| L4 | Another folder is chosen, then the usual one again | Revision numbers restart at 1; later edits are ignored on the other computer until the old number is passed | 43S1 |
| L5 | The folder goes back to an older file | The newer edit stays on its own computer and is never sent again | 43S1 |

L1 is the most likely one (one computer offline, or two edits within the cloud client's delay). L2 and L3 need unlucky timing. L4 needs a change of folder.

Already correct, and kept by tests: an edit that wasn't published yet becomes a conflict; computers that take turns are never asked anything.

## 2. Cause

`SyncReconciliation.Decide` takes a received file without asking when the local content equals `SyncedContentHash`. That says "unchanged since I last shared", not "the other computer had my version when it made this one". The file doesn't say which versions it was made from, so the two can't be told apart. In addition:

- Publishing never looks at the file it replaces (L2).
- The recorded state is the one read before the file was written, so a count made meanwhile is lost; and content can change without a new number (L3).
- `ClearAllAsync` on a folder change also forgets the numbers already used (L4).
- A file with a known number is skipped, even if this computer has published something newer (L5).

## 3. Options compared

| Option | Verdict |
|---|---|
| **A. Each file says which versions it includes** (one number per computer) | **Recommended.** Finds every case exactly; no database change; older versions ignore the field |
| B. One file per computer, as Placement Sync does | Safe, but a new folder layout. RC.16 would no longer exchange these records with RC.17 |
| C. Read the cloud client's renamed copies | Not dependable: names and behaviour differ, and the copy may arrive late or never |
| D. Ask whenever a file replaces something this computer published | No format change, but asks after every ordinary change of computer |
| E. Keep a copy of whatever is replaced | The loss would still be silent; needs new storage and screens |
| F. Later time wins | Computer clocks differ, and one edit is still lost silently |

## 4. Recommended repair

### 4.1 One optional field in the shared file

`SyncEnvelope.Includes`: for each computer id, the highest revision this version was made from. Example: `"Includes": { "<A>": 12, "<B>": 7 }`. Computer ids are already in these files. The size is bounded by the number of computers.

- `SyncSchemaVersion` stays 1. RC.16 reads files with the unknown field normally and leaves it out when it writes (tested with today's reader, which has no such field).
- Not raised to 2: RC.16 would then refuse the file *and overwrite it* (L2).
- No SQLite migration: schema 18 stays, so going back to RC.16 stays possible. The one local fact needed ("did I publish what I hold, or receive it?") fits an existing column: `SyncedRevision` becomes the last revision this computer *published*, so it is lower than `LocalRevision` after receiving. No code reads that column for a decision today, and RC.16 doesn't either.

### 4.2 Receiving

With unchanged local content, a file (or deletion) is applied without asking only if it includes the version held here:

- published here: `Includes[this computer] ≥ SyncedRevision`;
- received: `Includes[LastRemoteDeviceId] ≥ LastRemoteRevision`, or a later file of that same computer.

Otherwise it is a conflict, kept and shown by the existing conflict screens. Changed local content stays a conflict as today. Identical content, or the same ERT meaning, still agrees silently.

### 4.3 Publishing

1. Read the file that is about to be replaced. If it isn't one this computer has taken in, don't write; the pass is repeated soon. A file from a newer version is never replaced. A damaged file isn't replaced silently either; how it is reported is settled in 43S2 with the existing "unreadable file" status.
2. `Includes` = that file's `Includes` and its own computer and revision, plus the last received revision, plus the new own revision.
3. The new number is higher than `LocalRevision`, the last published one and any number of this computer found in the folder, whenever the content differs (L3, L4).
4. After writing, the state is read again and updated in one transaction; a count made meanwhile is kept. `MarkLocalChangeAsync` becomes one atomic increment.
5. If the folder shows an older file whose version is included in the one published here, publish again (L5).

A small gap between step 1 and the write remains, because no lock spans two computers. The result is then L1, which is now noticed.

### 4.4 Decisions on a conflict

"Keep this computer's version" publishes with the reviewed version included. If a newer file has arrived since, that one isn't included, so the other computer is asked rather than overwritten. The other actions record the same facts. Wording and screens don't change.

### 4.5 First contact and mixed versions

- **Both updated:** files written by RC.16 already carry computer id and revision, which is enough to start. A record last *received* before the update could ask once; a first pass that finds the file unchanged sets the marker and avoids that.
- **One still on RC.16:** its files don't say what they include. The updated computer either asks (safe, more questions) or applies them as today (L1 remains there): decision 2. **RC.16 itself can't be repaired from outside; its own edits stay at risk until it is updated.** Release notes must say to update both computers.
- Three or more computers work with the same rule.

### 4.6 Closing and updating

Today: `StopAsync` waits without a limit for a pass started by the 5-minute timer, but doesn't wait for or cancel one started for any other reason; a pass that is running can also start another afterwards. Installing an update doesn't call it.

Plan:
- One stop for every kind of pass, for closing and for updating: refuse new passes, cancel the running one between records, wait **at most 2 seconds**, together with the other stops so that they don't add up.
- **What may be recorded as shared:** only a file that has been completely written. Writing and recording one record is not cancelled halfway. If the app ends in between, the record is published once more at the next start, which is harmless with §4.3.
- Edits are saved on the computer before this. No extra pass is added; unsent edits go out at the next start, as today.

## 5. Evidence for the rule

A scratch model (outside the repository) of one record played 20,000 random schedules per row: edits, passes, uploads won or lost, conflict decisions. L2–L4 timing isn't in the model. The code must still pass the real tests.

| Fleet | Lost without a question | Asked without need |
|---|---:|---:|
| Two computers today | 12,943 | 0 |
| **Two repaired** | **0** | **0** |
| One repaired, one RC.16, asking | 5,485, all on the RC.16 computer | 2,260 |
| Three today | 28,001 | 0 |
| Three repaired | 0 (see note) | 62 |

Taking turns 200 times: repaired computers never asked. With one RC.16 computer the repaired one asked after each of its turns (99 of 100), which is the cost of decision 2.

Note: with three computers the model counted one case. It was examined: the person at one computer had chosen the other version, and the file includes that decision. That is a decision, not a silent loss.

## 6. Owner decisions needed

1. **Sync files:** allow the one optional field (§4.1). Format version, database and folder layout stay as they are.
2. **While one computer is still on RC.16:** ask on the updated computer (recommended), or keep today's silent replacing.
3. **Closing and updating:** wait at most 2 seconds for Personal Sync (§4.6).

## 7. Later phases, each with its own go-ahead

**43S2 — implementation.** §4 for all record types and the conflict decisions; one shared publishing path instead of four copies, only where needed. Every `Defect_…` test changes to the outcome in its comment; existing Personal Sync tests stay unchanged unless one asserts a loss, which is reported first. Also needed: mixed-version runs with files written by the real RC.16 format, state rows from RC.16, going back to RC.16, random schedules with the real service, and specification text for §16.

**43S3 — integrated validation.** Personal Sync and Placement Sync together, both ways of ending the app, automated as far as possible. Whatever is left for Windows goes into the existing short checklist, not a new one.

Required before RC.17 is published: 43S2, 43S3, and the postponed Placement checks. (All done by 2026-12-21; see the roadmap in [Phase 43C](phase43c-placement-personal-sync-architecture.md) §18.5.)

## 8. Validation (2026-12-21, on a Mac)

Release build: 0 warnings, 0 errors. All deterministic tests: 7,839 passed, 0 failed, 0 skipped (7,816 before; 23 new). Repository guards: 31 of 31. No package was built, because the app is unchanged. The Personal Sync rules are the ones in RC.16: since its tag only a path helper, a test seam in the file writer and folder checks for Placement changed. No Windows check is needed for this phase.

## 9. Reviews

**Product specification:** Reviewed — no changes required
**Architecture documentation:** Updated

Requirements change only when the owner decides §6; 43S2 updates specification §16 with the code. `docs/architecture/personal-sync.md` and 43C §18.2 now point here. Schema 18, envelope 1, draft payload 4 and finalized snapshot 2 are unchanged.
