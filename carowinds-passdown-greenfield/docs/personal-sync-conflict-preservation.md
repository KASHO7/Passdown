# Personal Sync: conflict preservation

Status: **implemented and tested automatically on a Mac, on the local branch `fix/personal-sync-conflict-preservation` from `main` at `a03a96f`. Not pushed, not merged, not released,
not checked on Windows or on a real OneDrive.** Authorized by the owner on 2026-12-26 (all three parts of the audit's proposal). RC.17 has the defects described here.

Records concerned: Passdown drafts, Operational Notes, monthly Early Ride Time (ERT), ERT date overrides, and their deletions. Finalized History and price history are unchanged.

## 1. What could be lost

Reproduced in the audit of 2026-12-26 on RC.17 and `main`, with synthetic records. The letters are the audit's case numbers and are used in the test names.

| Cause | Effect | Cases |
|---|---|---|
| An item was stored first and its sync status afterwards | If the second write failed, the save counted as failed although it was stored; the next edit recorded a conflict that was none. Or the text went out under a number the other computer had seen, and its next edit replaced it | B1–B7, D2, D4, E1, R5, R6 |
| One version can wait per item, and a save could replace it | The version of the other computer was then nowhere any more. Needs no fault: two windows, or a month saved from an old base, are enough | R1, R1b, A8, R3 |
| A waiting version could lose the state that protects it | The next import or export went over it | A6, A7, E2 |
| Choosing another sync folder deleted waiting versions | The only copy of the other version could be gone | R2 |
| A file replaced a version it wasn't made from | An edit that had been published but not yet seen was lost | A1, A3 (Phase 43S1/43S2) |
| "Keep This Device" was sent, then not recorded | Choosing the other version afterwards left both computers different, and both reported being up to date | C2 |
| A pass ran between reading and writing the sync status | A conflict just recorded was overwritten | C1 |

## 2. The correction

**Part 1, the approved repair of Phases 43S2 and 43S3**, adapted to `main`. A shared file names the versions it was made from (`Includes`); only such a file replaces the version held here
without asking. Files that can't be read are never replaced. Numbers are never used twice. Closing and updating stop Personal Sync within 2 seconds. Nothing of Placement is included.

**Part 2, one transaction.** The item, a recorded conflict and the sync status are stored together or not at all: Passdown saves, creating, editing and resolving notes, adding, updating and
removing them in a Passdown, ERT for a month and for a day, with and without an open editor. A sync is requested only after the commit. When storing fails, the failure is shown, the text stays
in its editor, and saving again stores it.

**Part 3, the waiting version is protected.** No schema change was needed.

- A save that would need the place of a *different* waiting version is refused (`UndecidedConflictException`): nothing is stored, the text stays, and the message says where to decide. The
  same content is no reason to refuse.
- Before anything is imported, a waiting version without its state gets it back; a state without its version is compared with the folder again.
- Choosing another folder keeps waiting versions.
- The conflict review decides only between the two versions on screen; if either has changed meanwhile, both are shown again and nothing is decided.

**C2, the interrupted decision.** The three parts alone did not remove it, so it has its own small correction, without a format change: the decision is written, then the file, then both are
committed. If the app ends in between, the conflict is still open, and whichever version is then chosen reaches the other computers, because a pass that finds this computer's own file with other
content than it holds sends the held version again. This also settles false agreements RC.17 has already recorded.

**Found by the independent review of the first version of this correction, reproduced and corrected (cases P1–P5).**

- *P1.* A version saved here, for example in a second window, waited under the other computer's number. Chosen, it was never sent; or it went away when the other computer agreed with the stored one. It now has no
  number and counts as a change made here. Present in RC.17.
- *P2, P3.* A decision could go out under a number the other computer had already seen and was ignored as old: after returning to an earlier folder, or after an interrupted edit of rides. The new number is now
  higher than any the file in the folder was made from.
- *P4.* Right after choosing another folder, before the first sync there, "Keep This Device" used the numbers of the old folder. It is now refused with "Choose Sync Now first". Present in RC.17.
- "Review Conflicts" is shown as soon as a conflict exists; before, Settings counted conflicts only at the start and after Sync Now. A decision is also held back when this computer's version was saved again meanwhile.

- *P5, found by the second review.* After returning to an earlier folder this computer counted from the beginning, so the other one could ignore an ordinary edit as old and its older version came back.
  The count now goes on for every record that exists here. Both cases also fail on `a03a96f`; by reading, the computers silently stay different there.

**What the user sees.** Refused text is never dropped without a word. A refused note stays open while Settings is opened to decide its conflict. A refused ERT change holds the date until it is saved or its
panel is closed. Closing warns once per text; two closes in a row always end the app. The conflict review says what each choice does, and now also shows the daily notes and differences in included notes, shows, products and
sections; before, two versions that differed only there looked the same.

## 3. Compatibility

- SQLite schema 18, envelope version 1, draft payload 4 and the folder layout are unchanged. The only format change is the optional field `Includes`.
- **All computers that use Personal Sync must be updated together.** Older versions can read the new files, but reading them does not make mixed use safe: an older computer can still lose its own
  edits, and an updated one asks when it can't tell. Release notes must say so.
- Upgrade: databases with open conflicts or leftovers of RC.17 are repaired by the first pass. A version RC.17 has already deleted can't be brought back.
- Going back to RC.17 is possible with the same database and folder. The old defects are then back as well.

## 4. Tests

- `ConflictPreservationTests` (44 cases): the audit's cases on the real services, with a database per simulated computer and a shared local folder. **On `a03a96f` 37 of them fail**; the 7 others guard behavior
  that was already right.
- `RefusedTextTests`: refused notes and ERT, date change, closing, deciding in Settings meanwhile, a changed conflict, a stuck pass. `Phase43S1LostEditTests` came with Part 1.
- **Changed expectations, with reason.** Three cases of `OperationalNoteFailurePathTests` expected a note to be stored although its sync status could not be written. That was the defect. They are replaced by a test that
  nothing is stored, the associate is told, the typed text stays and trying again works. Older `SyncReconciliationTests` were adapted as described in the Phase 43S2 record.
- **Ended processes and mixed versions** (disposable program, one process per action, not in the repository). The process was killed during "Keep This Device" (12 times, 6 of them as soon as the file appeared),
  while saving (8) and while importing (6): no version was lost and no false agreement remained. The same kill in "Keep This Device" with the code of `a03a96f` left the computers
  different and "up to date" in 3 of 3. Upgrade, going back, and one old with one new computer behaved as described in section 3.
- Pictures of the messages in Light and Dark at 960 × 640 and 1280 × 860 with synthetic data: `tools/visual-fixtures`, scenarios `SyncConflict-*`.

## 5. Known limits

- One version waits per item. A further version of the other computer stays in the folder with its author until the decision. If its author replaces it meanwhile, only the newest is there.
- "The other version" is replaced by "Use Other Device", and this computer's by the same choice: the version not chosen is not kept.
- A damaged file in the folder keeps its item waiting until it is restored. Settings names it.
- With three or more computers there can be a needless question.
- Text typed but never saved in the ERT panel is still discarded by a date change, as always (Phase 36C); only text whose save failed holds the date. The same applies to a note that was never saved when the app closes.
- The conflict count of finalized History records in the status line is a separate, open finding. Conflicts of finalized records are not kept when the folder changes, as before: those records never change, and their
  files stay in the old folder.
- A record deleted here loses its count when the folder changes, and its deletion is not announced to the new folder, as before.
- Two versions with exactly the same text count as one, also when they were written on different computers.

## 6. Windows checks still to be done

Nothing here has run on Windows. Use a test account with made-up records, two computers or two accounts, and a local shared folder, never the work folder. When a package is authorized:

1. Edit the same Passdown on both computers, sync both. *One of them asks; both versions are shown, with their daily notes.*
2. Choose Keep This Device, sync both. *Both show that version.*
3. Repeat 1, choose Use Other Device. *Both show the other version.*
4. With a conflict waiting, keep typing in that Passdown. *It is saved; the conflict is still there.*
5. Open the app in two windows with a conflict waiting. Change the Passdown in one, then in the other. *The second says "Not saved yet" and keeps the text. Decide in Settings, then Retry Save works.*
6. Do the same with an Operational Note. *Settings can be opened, and the note is still in its editor afterwards.*
7. Close the app while "Not saved yet" is shown. *It stays open once and says why; closing again ends it.*
8. With a conflict waiting, choose another sync folder, then sync. *The conflict is still there.*
9. End the app in Task Manager right after choosing Keep This Device. Start it and sync both. *Both agree, or the conflict is asked again.*
10. Close the app during a sync. *It ends within a few seconds; the next start continues.*

Specialist check, later: the five OneDrive checks prepared for Phase 43E.

## 7. Maintenance

**Product specification:** Updated — §16.4 and §16.7 (owner approvals of 2026-12-21 and 2026-12-26).

**Architecture documentation:** Updated — `personal-sync.md`, `application-lifecycle.md` and `desktop-ui.md` in `docs/architecture/`, dated notes in `docs/personal-sync-architecture.md`, corrected statements in
`docs/passdown-text-loss-fix.md`. No new dependency.
