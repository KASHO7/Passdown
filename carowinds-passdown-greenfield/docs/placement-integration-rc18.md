# Placement and Insights on `main` for RC.18

Status: implemented locally on `integration/rc18-placement` (from `main` `e5c39a1`). Not pushed, not released, not checked on Windows.
Authorized by the owner on 2026-12-29 (PLACEMENT INTEGRATION WINS, stages 1–4).

## What was brought together

- One integration commit (`9b4ecfd`) of the completed Placement application work at `b058613`: safe saving, the name-pick fix, Morning Message
  typography, Placement Sync and Placement Insights. Its step-by-step history stays on the two local Placement branches, which are unchanged.
- `main`'s Personal Sync, finalized History, recovery, backup helper, database (schema 19), database library and version number are kept. Placement
  adds its folder in the sync path, two options of the atomic writer and the check for the app's own data folder.
- **Left out on purpose:** the later application and packaging changes of the Placement branches (disk flush in tests, package validation, test tools) and
  the separate text-loss corrections, all of which `main` already has in their reviewed form; the shared Claude Code files and agent evaluations, which are not part of the
  application and stay on the Placement branches.
- Placement Insights ships with People, Locations, Matrix, Gaps and the read-only **Names to check**. Saying who such a name is (Phase 44C) is deferred until
  after RC.18.

## Corrected risks

| # | Before | Now |
|---|---|---|
| 1 | Placement Sync gave a folder that already held data, but had lost its identity file, a new identity | It reads and writes nothing, says so, and goes on when the file is back |
| 2 | After a postponed update Placement Sync stayed stopped until the next start | It goes on with the same choice, and reports what arrived meanwhile |
| 3 | An update went on while entries kept by an earlier run waited | It is postponed until Placement has been opened and has taken them in. Closing never waits for them |
| 4 | A closed date range of a combined location stayed on the removed one: its days were open and the computers never settled | The range moves with the location. Ranges already left behind are repaired by the next pass |
| 5 | Damaged files, or files of a newer version, were skipped while the status said complete | The status says that some files couldn't be used, or that an update is needed |

The closing order was the remaining risk of the assessment and is solved by the integration itself: one `AppShutdownSequence` for closing and for
updating, with `main`'s protection of unsaved text and the bounded stop of both synchronizations.

## Data safety

`Rc18DataSafetyTests` with made-up data, the real stores, database steps and backup helper:

- An RC.17 data folder (schema 18, with drafts, notes, a History PDF, placement, rules, roster and message files) keeps every row and file. The
  database becomes version 19; Placement Sync stays off and creates nothing.
- The backup holds everything Placement keeps, also with Placement Sync on.
- **Older data restored on a computer that shared newer values since:** the ordinary pass publishes nothing and asks for a comparison. After it, different
  values are a conflict and newer dates come back. No newer shared value is replaced without a decision.
- **Older data restored when this computer shared nothing since:** synchronization goes on by itself and takes in the newer values.

## Limits

- A folder whose identity file is lost for good needs that file back (for example from OneDrive's version history or recycle bin), or another folder.
- If an updater is already waiting after a postponed update, closing the app installs it, as the message says. A placement that then can't be saved is kept on
  this computer and closing goes on, so the update installs while that entry waits for the next start. It belongs to the open **Not Now** question below.
- Skipped files are said in Settings → Placement Sync, not on the Placement page.
- The restore checks ran on the Mac. OneDrive and Windows: [plan](windows-validation-rc18.md), not run.
- RC.17 has no Placement Sync, so it ignores the Placement files in a shared folder. Personal Sync between RC.17 and RC.18 computers is not claimed to be safe:
  all computers are updated together.
- Known intermittent, unchanged: one sync retry test, and one print preview test that can hang
  ([testing guide](architecture/testing-and-performance.md)).
- Still open for the owner: keeping verified **future** park hours when an answer has none, and **Not Now** really cancelling a pending installation.
  Neither is implemented.

## Checks

All on the Mac, 2026-12-29, with made-up data:

- **Complete run** on `acbcf78`: 8,840 passed, none failed or skipped, clean build without warnings. Only this document changed afterwards.
- **Before and after:** the regression tests of risks 1 to 5 failed before their corrections and pass now.
- **Pictures** of Day, Week, Overview, roster, Insights and Placement Sync in Light and Dark: no regression found. Rendered views, not Windows.
- **Independent review** of `7232557`: no data loss, no overwritten shared value and no way to block closing found. It asked for two corrections: a refused conflict choice counted as a
  synchronization (the status could say complete, and a change just saved stopped waiting until the next start), and a wrong step in the Windows plan. Both are corrected, the
  first with tests that failed before; so is a message about the identity file. Its fourth point is the limit about a waiting updater above. The corrections
  themselves were tested, not reviewed again.
