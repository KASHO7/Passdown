# Finalized History: keeping other versions and their PDFs

Status: **Stage 1 (storage and upgrade) implemented on the local branch `fix/finalized-history-preservation`; not pushed, not released, not run on Windows.** Approved scope: owner decisions of 2026-12-26 on the
finalized History audit. Baseline: `main` `6514c69`. Nothing on screen changes yet: these versions are kept, but can't be seen in the app before Stage 2.

## 1. Problem

One operating date has one finalized record on a computer (`finalized_passdowns`, unique date, insert-only). Another computer's version of the same date is a conflict: its text goes to `sync_conflicts`, its verified PDF is read and discarded. If its PDF is
missing or damaged, not even the text is kept. `sync_conflicts` holds one row per record ID, so a second different version with the same ID is only noted, not kept. The same ID and text with another PDF is treated as equal.

## 2. Schema 19: `finalized_passdown_versions`

| Column | Content |
|---|---|
| `version_id` | Local number, never sent |
| `record_id`, `passdown_date`, `finalized_at_utc`, `origin`, `snapshot_schema_version`, `content_hash`, `pdf_sha256`, `pdf_size_bytes` | What the version declares about itself. **All eight together identify it** (UNIQUE, never empty; the PDF checksum in lower case) |
| `payload_schema_version`, `payload_json` | The record as received, text included; for rows made by the upgrade, as `sync_conflicts` had it |
| `published_by_device_id` | Computer named in the file when first seen; empty when unknown, and then filled in once. Not part of the identity: another computer may pass the same version on |
| `first_seen_at_utc` | |
| `pdf_state` | `Kept`, `Missing` (not there or not readable yet) or `Unverified` (there, but not the declared one, or too large) |
| `pdf_bytes`, `pdf_kept_at_utc` | Only with `Kept`; a CHECK ties state, bytes and size together |
| `reviewed_at_utc` | Always empty in Stage 1; reserved for Stage 2 so that no further upgrade is needed |

The identity has no file name and no single ID in it, so any number of versions per ID and per date fit. A row is never deleted. Only two things in it change: `Missing` and `Unverified` may change into each other or
into `Kept`, and an unknown computer may become known. A `Kept` PDF and the text never change.

**Division of work.** `sync_conflicts` and `sync_entity_state` stay the only authority on whether a record may be exported, exactly as today (`RepairConflictStatesAsync`, `ReconcileSyncSpaceAsync`, `HistoryFileProtection` except for section 4, and `SyncTransferGate` are not
changed). The new table only keeps versions. (The first design took an existing row as a reason to skip the rest of the import; the architecture review showed that a
conflict would then not get its computer back after a folder change, so only the reading of the PDF is skipped.) `finalized_passdowns` stays the primary record and is never changed.

## 3. PDF ownership

A PDF is stored only if its SHA-256 and size equal what the version itself declares, checked by the importer and again by the repository when writing, and again when read back. File name, date or place never connect a PDF with a text. A PDF
that doesn't match is not stored; the file stays in the folder, and the version is `Unverified`. "Damaged" is never claimed, because damage and another version's PDF can't be told apart in general.

## 4. What the import does

After the existing checks of the text (identity, format, content hash), which don't change:

| Situation | Today | Stage 1 |
|---|---|---|
| Date free, PDF right | becomes the primary record | same |
| Date free, PDF missing, locked, wrong or too large | nothing kept | version kept without PDF; counts as today |
| Date free, PDF arrives later | becomes primary | same; the earlier row stays and is marked as being the primary record (`IsPrimaryRecord`), so that no list shows it as another version |
| Date taken or same ID with other text, PDF right | text only | version with PDF, conflict and state in **one transaction** |
| The same, PDF missing or wrong | nothing kept | version kept without PDF; no change to conflict and state |
| Its PDF arrives later | text only | version completed, conflict and state recorded, one transaction |
| Same ID and text, other PDF, or the own record has no PDF | difference lost | version kept with its PDF; the primary record is not changed (no backfilling) |
| The same version again | one row | one row, nothing written |
| Exactly the primary record | unchanged | unchanged, no version row |

The version is written after the conflict and the state inside the transaction: those read through a second connection, and a large PDF can make SQLite lock the file before the commit.
If the database refuses to store a version (disk full, busy), nothing of it is stored, it counts as one failed file, the pass goes on with the others, the error code is logged, and it is tried again after 15 s, then at growing intervals of up to 5 minutes, also when a conflict is waiting.
Its file in the folder is not overwritten meanwhile: `HistoryFileProtection` now compares the whole identity. Other database errors end the pass, as before.
The service can't be created with this store and without transactions.

A `Kept` version whose date or ID is taken isn't read from the folder again; the conflict is still counted as before. So a pair whose PDF disappears later still counts as a conflict, not as "waiting for its PDF".

If a date is finalized here at the very moment another computer's record for it is taken in, the import fails for that file and the next pass treats it as the conflict it is.

Files published under this computer's own number are still skipped (Stage 4). Counting, list, review, repair and recovery are Stages 2 to 4.

## 5. Upgrade 18 to 19

One transaction of the existing runner, which first makes and checks a complete backup; without it, no upgrade. It creates the table and copies each finalized record's text from `sync_conflicts` as `Missing`, with its computer number unless that was lost by a folder
change. The originals stay. A row that doesn't pass the checks for received files (record number, format, checksum) is left alone and
doesn't stop the upgrade; an error of the database does. No PDF is invented; the next sync that sees the right PDF adds it. An interruption leaves 18; a second start does nothing.

**There is no way back without loss.** RC.17 refuses a database of version 19. Going back means restoring the backup made by the upgrade, and **everything made after the upgrade is then missing** on that computer: records, notes, drafts,
settings in the database. That backup lies on the same disk as the database.

The upgrade needs free space for a complete copy of the database, plus the margin of the existing backup. RC.18 makes a backup of its own before it installs, so an update from RC.17 can leave two copies.

## 6. Compatibility

- **Shared files:** unchanged. RC.17 reads them, and still discards the PDFs of others. Mixed versions are not safe because of that; all computers are to be updated together.
- **Placement** (`c693067`, `af746a9`, corrections `9160088`, `ee8f818`): all have 18 as their last migration and keep their own data in JSON files, so number 19 is free. Their sync code is older than PR #28.
- **Database library:** `main` has Microsoft.Data.Sqlite 10.0.13, Placement 10.0.11. Stage 1 uses only features both have.
- **Order:** finish the History stages on `main`, then bring `main` (library, PR #28, History) into Placement, then its text-loss corrections. No Placement build may use number 19 for something else; a Placement test build refuses a database upgraded by
  `main`. Test lists of the upgrades and `App.axaml.cs` will need merging by hand.

## 7. Size

Measured on a Mac with made-up data: 1,000 versions with a 60,000-byte PDF and 5,000 bytes of text each make the database 65.8 MB larger; one is stored in 0.4 ms (median), and listing all 1,000 without texts and PDFs takes 4 ms. At 250 dates a year with
one other version each that is about 16 MB a year. Nothing is deleted automatically and there is no limit on their number; a single PDF is limited to 64 MB as before. Database backups contain the PDFs and grow with them.

## 8. Known gaps after Stage 1

- If the publishing computer is gone and the pair in the folder is damaged, nobody repairs the folder. A computer that has received the version keeps it; one that hasn't can't get the PDF.
- With one ID and two texts, one version is never exported (its file name is taken). It stays the primary record on its own computer; the other computer doesn't learn of it. Random IDs make this unlikely.
- Both need a change of the shared folder and belong to later stages.
- A PDF that isn't the declared one is not stored, only noted. It stays in the folder; if the folder is lost, so is that file.
- A stored PDF that is damaged inside the database later is no longer handed out, but not read from the folder again either.
- Any difference in the declared data makes a version of its own, also one only in the time it was made. Telling such versions apart from real ones is Stage 2.
- The number of conflicts shown in Settings is still what the last sync found. Text kept without its PDF adds nothing to it.

## 9. Tests

`FinalizedVersionPreservationTests` (37 cases: simulated computers with real databases and local folders), `FinalizedVersionMigrationTests` (7 cases: a synthetic RC.17 database, its backup, no space, unusable backup folder, error, full disk, an end in the middle,
restoring), `FinalizedVersionCompositionTests` (the app really passes the store). With the import code of `6514c69` and the same table, 30 of the first 32 cases fail; the two others test the store by itself. Five came with the independent review of the implementation, as did a test of the coordinator: a failed store could be overwritten by the export of the same pass, and
was not tried again soon beside a waiting conflict. Both are corrected. A second
review found that the first correction let one file without a PDF checksum stop every sync; that is corrected and tested too (`FolderChoiceAndHistoryTests`).

Older tests adapted, not loosened: the lists of upgrades and the current number (also in the test that the appearance setting has no upgrade of its own); `Rc11MigrationSafetyTests` no longer demands that the app has no upgrade 19, but still the first 18 in order; one case of `FolderChoiceAndHistoryTests` that stands for a computer that
remembers nothing also empties the new table, and what happens when it doesn't is a test of its own; another now expects the PDF that was lost before.

## 10. Plan

| Stage | Content | Status |
|---|---|---|
| 1 | Storage, upgrade, keeping versions | This document |
| 2 | Honest count, list of versions with their PDFs, "Reviewed" (`reviewed_at_utc` is there), differences only in the creation time apart from real ones | Needs its own authorization |
| 3 | Notice when a file in the folder was damaged, deleted or belongs to a newer version; explicit repair and resend. To keep the unexpected PDFs too, it needs a further table: number 20, or an addition to 19 as long as 19 hasn't been released | Same |
| 4 | Recovery after a lost database, with the recovered version beside an existing one | Same |
| 5 | Validation on Windows and with a real OneDrive | Same |

**OPERATIONAL DATA BACKUP WINS (high priority, separate task, owner decision of 2026-12-26; not started):** before RC.18 is installed on the owner's computers there must be a checked backup of the operational data, database and finalized PDFs included, on another
disk, and a restoration that was tried. The upgrade can't be undone without losing later work, and its own backup lies on the same disk. No backup screen is part of Stage 1.

## 11. Maintenance

**Product specification:** Updated — §16.4, §16.7 (owner decisions of 2026-12-26).

**Architecture documentation:** Updated — `docs/architecture.md`, `data-and-persistence.md`, `personal-sync.md`; superseded statements marked in `docs/personal-sync-conflict-preservation.md`. No new dependency, no change of the shared files.
