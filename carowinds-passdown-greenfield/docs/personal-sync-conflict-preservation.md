# Personal Sync: conflict preservation

Status: **merged to `main` on 2026-12-26 as pull request #28 (merge commit `5ec4e42`; same content as the reviewed and tested `c5ed5eb`). Not released; RC.17 has the defects described here.** Tested automatically on a Mac.
On Windows the owner reported "All fine" for the ten checks as a whole on 2026-12-26; the results of checks 9 and 10 are unconfirmed (section 7). **Not checked on a real OneDrive.** Authorized by the owner on 2026-12-26 (all three
parts of the audit's proposal, then the corrections of section 6, then the merge).

Records concerned: Passdown drafts, Operational Notes, monthly Early Ride Time (ERT), ERT date overrides, and their deletions. Section 6 adds finalized History, the choice of folder, and test isolation.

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

- (This correction only; schema 19 came after it.) SQLite schema 18, envelope version 1, draft payload 4 and the folder layout are unchanged. The only format change is the optional field `Includes`.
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
- The conflict count of finalized History records in the status line is a separate, open finding. Section 6 says what is kept of a finalized version.
- A record deleted here loses its count when the folder changes, and its deletion is not announced to the new folder, as before.
- Two versions with exactly the same text count as one, also when they were written on different computers.

## 6. Folder changes, finalized History and test isolation

Found by the last check before pushing, reproduced on `afbffce`, corrected with the owner's authorization of 2026-12-26.

**Finalized History (B).** Choosing another folder deleted the waiting version of a finalized record. With the same record id and a missing PDF, the other record's file in the old folder was even overwritten.
Now the waiting version stays through folder changes, restarts and the way back, and `HistoryFileProtection` lets a file be written only if it is exactly this record, or nothing of another one is there.
A folder that has nothing of the other version still gets this computer's own record; that settles nothing, and the other version goes on waiting.
One mix can't be told apart: this computer's own JSON with a PDF that isn't its own. The PDF is then taken as damaged and put right.

> **Superseded on 2026-12-26 by schema 19 (local branch, unreleased):** its PDF is now kept too, see [finalized-history-preservation.md](finalized-history-preservation.md). The list and the count are still open.

*What is kept of the other finalized version:* its text (the complete snapshot, with the checksum of its PDF) in this computer's database. **Its PDF is not kept here.** It is only in the old folder and on the computer that made
it; if both are gone, it can't be recovered. The app does not list waiting finalized versions and offers no choice for them: Settings gives only the number a sync has just found, which is 0 in a new folder
although one waits. That count is the separate, open finding. Ways to keep the PDF, none implemented: a file beside the database (no schema change, but its own cleanup and backup rules), a new database column (schema change),
or copying the pair to the new folder (tells other computers about a version nobody has decided on). The first is recommended, together with a way to see these versions.

**The user's settings (C).** A sync that noted its folder wrote back all settings as it had read them. A folder chosen, or a sync switched off, in that moment was undone, and the next sync sent records to the earlier folder.
Also, a message about a failed change could stay after it had worked (found by the independent review of this correction, as were a late reading of the settings that could still create the manifest in the earlier folder, and
an own record that was never sent again after a conflict with the same id).
Now the sync changes only its own field, under a lock that also holds between two windows, and every single transfer first asks for a turn (`SyncTransferGate`) that reads the stored settings again.

*What a change means for a sync that is running:* the choice is stored first. The one record being transferred may still end; no other starts. The app waits up to 5 seconds for it, and says so if the new folder can't be checked yet. If the disk or network hangs longer, or another
window is transferring, that one record can still arrive in the earlier folder afterwards. Files already there stay there. The status under "Personal Sync" is up to date after the next sync or when Settings is opened.

**Test isolation (E).** Some tests could reach the real folder of the app for its lock file and template choice. All places now come from `AppPaths`; both test projects replace them before anything else runs, however they
are started, and asking too late is an error instead of a silent return. The shared runner adds a second barrier. The places in the application are unchanged.

**Tests.** `FolderChoiceAndHistoryTests` (33 cases): of the first 29, 24 fail with the synchronization code of `afbffce`, and the 5 others guard behavior that was right; 4 came with the review. `SyncSettingsChoiceTests` (Settings screen) and `TestStorageTests`.
Three older tests were adapted, not loosened: two compared a default folder that is now isolated and check the rule for it instead, and one lists the files beside the settings file, where an empty lock file now stays.
Two real processes on a Mac sharing one settings file: 0 of 300 choices undone. Switched off from a second process during a sync of 400 records, 3 times: at most the one record under way still arrived.

## 7. Windows validation

**Package (2026-12-26):** `RC17-PR28-LOCALTEST`, built from exactly `c5ed5eb`, shown as `0.1.0-rc.17-LOCALTEST.pr28`, SHA-256 `dadcdd1d90044ddb7084da66c216667433e50c4e732ffc49cc419faf9c38823c`; unsigned, local, never published.
Two new Windows accounts on one PC stood in for two computers A and B, with a plain local folder and made-up records.

**Result: the owner reported "All fine" for the whole list on 2026-12-26.** That is overall acceptance; no results per check, Windows version or notes were given.

| # | Check | Expected |
|---|---|---|
| 1 | A conflict made with RC.17 and left open; then this version on the same data | Conflict and both texts are still there, also after typing and a restart; the choice reaches both |
| 2 | Conflicts on two Passdowns and a note at once; a newer version of one arrives while it waits | Three conflicts, nothing replaced without asking; both agree afterwards |
| 3 | The app open twice, a conflict waiting, the same Passdown changed in both | The second save is refused and the text stays; closing asks once; Retry Save works after the decision |
| 4 | The same with an Operational Note | The same, also after a visit to Settings |
| 5 | Early Ride Time of a month and of a day, changed on both | Each choice counts for its own month or day |
| 6 | The app ended in Task Manager right after Keep This Device | Both agree, or the conflict is asked again |
| 7 | Two finalized versions of one date; another folder and back | This computer's record and the other's files are unchanged |
| 8 | Typing and changing the date during Check Online; closing at once | All text is there, on its own date |
| 9 | Another folder chosen while an automatic sync is writing 3,000 made-up Passdowns | At most one more record in the first folder; later edits only in the second, also after a restart |
| 10 | Personal Sync switched off during such a sync | At most one more record; it stays off |

**Unconfirmed: checks 9 and 10.** Their helper prints pass, fail or inconclusive (the sync had ended before the change). Those lines were not reported, so it is not on record that the change fell into a running sync on Windows.

**Correction of the first list.** Before the merge this section told the owner to press **Sync Now** and at once choose another folder or switch sync off. That is impossible: Settings disables both controls during **Sync Now**. The checks use
the automatic sync instead, which leaves them usable.

**Outstanding: OneDrive.** Five separate checks with two computers and a new, empty test folder; none has been run: one folder with one ID; everyday use both ways; both change the same thing while apart; closing early and files kept online only;
the folder goes missing. Synchronization between two physical computers through a real OneDrive is untested. Two accounts on one PC don't replace it.

**Automated tests only:** storage faults, ends at exact moments inside a sync or a decision, damaged files, the same record id twice, unusual leftovers of RC.17.

## 8. Open findings and what RC.18 still needs

Not part of this correction. RC.18 is planned as one combined release of reliability and Placement. The owner keeps all of these as requirements before it; none has been started, and each needs its own authorization.

- **Finalized History (section 6):** count waiting versions correctly, keep the PDF of a conflicting version, never replace a PDF unintentionally, give access to waiting versions, and recover when the original folder is gone.
  Stage 1 of this, keeping the versions and PDFs, is implemented on a local branch: [finalized-history-preservation.md](finalized-history-preservation.md).
- **High priority, data preservation: installing an update can discard unsaved text.** Text typed in the last moment that can't be saved is lost when the app closes for an update; ordinary closing warns. The updater must
  make sure that installing an update cannot silently discard unsaved changes.
  Implemented on a local branch, not released: [updater-unsaved-text-protection.md](updater-unsaved-text-protection.md).
- **Operational data backup (high priority):** a checked backup and a tried restoration before RC.18 is installed on the owner's computers.
- **Placement:** integration, with the same reliability corrections.
- **Database library:** its integration.
- **Validation:** the results of checks 9 and 10 on Windows, the five OneDrive checks, and Windows checks of the work above.

Known limits that stay: a transfer already under way when the folder is changed or sync is switched off can finish; all computers sharing a folder must be updated together, because an older version can still lose its own edits; one version
waits per item, a further one stays in the shared folder.

For the later UI/UX work, provisionally planned for RC.19: the closing warning still counts hours later, so a second close then ends the app at once; Early Ride Time text that was typed but never saved is discarded by a date change; three wordings the
owner accepted for now; how easily a waiting conflict is found and understood.

## 9. Maintenance

**Product specification:** Updated — §16.4 and §16.7 (owner approvals of 2026-12-21 and 2026-12-26).

**Architecture documentation:** Updated — `personal-sync.md`, `application-lifecycle.md` and `desktop-ui.md` in `docs/architecture/`, dated notes in `docs/personal-sync-architecture.md`, corrected statements in
`docs/passdown-text-loss-fix.md`. No new dependency.
