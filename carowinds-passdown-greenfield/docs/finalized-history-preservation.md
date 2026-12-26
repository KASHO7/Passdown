# Finalized History: keeping other versions and their PDFs

Status: **Stage 1 (storage and upgrade) is on `main` since pull request 30 (2026-12-26, `a1c53af`). Stage 2 (count, list, "Reviewed", section 11) is implemented on the local branch `fix/finalized-history-review`, baseline `a1c53af`; not pushed.** Neither is released or was run on
Windows. Approved scope: owner decisions of 2026-12-26 on the finalized History audit and on the Stage 2 proposal. Sections 1 to 9 describe Stage 1.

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
| `reviewed_at_utc` | When the version was marked as reviewed on this computer (Stage 2); empty while it isn't |

The identity isn't decided by a file name or an ID alone, so any number of versions per ID and per date fit. A row is never deleted. Only the mark (section 11) and two other things in it change: `Missing` and `Unverified` may change into each other or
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
- Any difference in the declared data makes a version of its own, also one only in the time it was made. Stage 2 tells such versions apart from real ones.
- The number of conflicts shown in Settings was what the last sync found. Corrected in Stage 2.

## 9. Tests

`FinalizedVersionPreservationTests` (37 cases: simulated computers with real databases and local folders), `FinalizedVersionMigrationTests` (7 cases: a synthetic RC.17 database, its backup, no space, unusable backup folder, error, full disk, an end in the middle,
restoring), `FinalizedVersionCompositionTests` (the app really passes the store). With the import code of `6514c69` and the same table, 30 of the first 32 cases fail; the two others test the store by itself. Five came with the independent review of the implementation, as did a test of the coordinator: a failed store could be overwritten by the export of the same pass, and
was not tried again soon beside a waiting conflict. Both are corrected. A second
review found that the first correction let one file without a PDF checksum stop every sync; that is corrected and tested too (`FolderChoiceAndHistoryTests`).

Older tests adapted, not loosened: the lists of upgrades and the current number (also in the test that the appearance setting has no upgrade of its own); `Rc11MigrationSafetyTests` no longer demands that the app has no upgrade 19, but still that the first 18 are registered; one case of `FolderChoiceAndHistoryTests` that stands for a computer that
remembers nothing also empties the new table, and what happens when it doesn't is a test of its own; another now expects the PDF that was lost before.

## 10. Plan

| Stage | Content | Status |
|---|---|---|
| 1 | Storage, upgrade, keeping versions | On `main` |
| 2 | Honest count, list of versions with their PDFs, "Reviewed" (`reviewed_at_utc`), differences only in the creation time apart from real ones | Implemented locally, section 11 |
| 3 | Notice when a file in the folder was damaged, deleted or belongs to a newer version; explicit repair and resend. To keep the unexpected PDFs too, it needs a further table: number 20, or an addition to 19 as long as 19 hasn't been released. **Open question, below** | Needs its own authorization |
| 4 | Recovery after a lost database, with the recovered version beside an existing one | Same |
| 5 | Validation on Windows and with a real OneDrive | Same |

**Open question for Stage 3 (recorded, not decided):** PDFs in the folder that match no version's declared checksum. First find out whether they belong to another version, are damaged or unrelated, can be tied to a version for certain, and are needed at all; then whether repair
or setting them aside is better. No further schema change is authorized for it.

**OPERATIONAL DATA BACKUP WINS (high priority, separate task, owner decision of 2026-12-26; not started):** before RC.18 is installed on the owner's computers there must be a checked backup of the operational data, database and finalized PDFs included, on another
disk, and a restoration that was tried. The upgrade can't be undone without losing later work, and its own backup lies on the same disk. No backup screen is part of Stage 1.

## 11. Stage 2: count, list and "Reviewed"

**Parts.** `IFinalizedVersionReviewRepository` (the same SQLite class) lists the rows without texts and PDFs, reads the texts to compare, and writes the mark. `FinalizedVersionComparison` compares, `FinalizedVersionReviewService` groups, counts, and gives the text and PDF of one version. `PassdownHistoryViewModel` and
`PersonalSyncSettingsViewModel` show it. The import, the coordinator, the shared files and the schema are unchanged.

### 11.1 Groups and count

The first rule that fits decides:

| | When | Group | Counted |
|---|---|---|---|
| 1 | It is this computer's own record (`IsPrimaryRecord`) | Not listed as another version | |
| 2 | **Its record number belongs to this computer's record of another date** | To review, also with equal content and without a record of its own date | **Yes** |
| 3 | No record of its date here, and the number is free | Waiting | No |
| 4 | The texts can't be compared | To review | **Yes** |
| 5 | The content differs | To review | **Yes** |
| 6 | The same record number as the record of its date, with another finalized time, format, text or PDF | To review | **Yes** |
| 7 | Anything else: only the creation time, the PDF's style, Scheduled or Recovery (or Manual) differ | Same content | No |

"To review" with a mark is "Reviewed" and not counted. Each version counts by itself; beside it stands the number of dates, by the version's own date. Rule 2 (owner decision of 2026-12-26): the sync never imports such a version, so it isn't waiting. History names the other date. Rule 7 holds with
equal and with different record numbers (owner decision of 2026-12-26: Scheduled or Recovery alone never counts), but hides nothing that an earlier rule finds. `FinalizedVersionReview.Of` and `FinalizedVersionComparison` hold the rules.

The count is always read from the database, never from a sync result, so it is the same after a restart, a folder change and with sync off. The same version again makes no new row, so it changes nothing. **A count that can't be read is shown as unknown, never as zero**, and rows read before stay.

### 11.2 What is compared, and what is left out

The two stored JSON texts are compared part by part, not what this version of the app understands of them; an unknown part or field therefore counts as a difference ("Other details"). Spaces, order and capital letters in texts count.

| Left out | Why |
|---|---|
| `GeneratedAtText` | The printed creation time. The only part of the content that is left out |
| Record number, finalized time, origin (Scheduled, Recovery, Manual), publishing computer | Not content: how and where the record was made. Finalized time, origin and computer are shown for each version |
| PDF checksum, size and state | Each computer chooses its own PDF style, so equal content gives different PDFs. The state is shown, but doesn't decide the group |

The note about unverified prices is content and counts. **In doubt it counts:** a text that can't be read, a stored text that isn't the declared one, a newer or contradictory format number, a part that is there twice. The same record number with other data is never "same content", except Scheduled, Recovery or Manual alone.

Texts and records never change, so a result is kept in memory while the app runs and is made again only for new versions, or if the date's record is another one.

### 11.3 "Reviewed"

The mark says "I have seen this". It chooses no winner. It writes `reviewed_at_utc` of one row and nothing else, can be taken back, stays through restarts and repeated deliveries, and is never sent. A new version is never marked by an earlier one's mark. If the PDF of a marked version arrives, the mark stays and the version says when the PDF came.
After every attempt the app shows what is stored: a failed save leaves "To review" and says so; if reading fails too, it says that the result is not certain.

### 11.4 Finding, text and PDF

- History lists a date once, with its other versions in a third line. A date without a record has a row of its own ("Not in History yet", or "Not in History" if the record number of all its versions is taken). The count above the list can narrow it to what is to review. The filter "Other versions" shows every date with one, whatever its group, and is there whenever any is kept, so **nothing to review never means nothing to find**. Search finds the groups, the computer and the PDF state.
- "Versions of this date" stands above the record, the record in History first. Everything below belongs to the chosen entry. With no other version, History looks as before.
- Open and Save take the PDF by the number of the chosen version, checked again by the repository; the record in History uses the existing way. While another entry loads, both are off, and an action already started keeps its own version. Without the declared PDF there is no button and no substitute. A copy of another version gets a file name of its own.
- Settings has a line "Finalized History" with the count and "Open History", apart from the sync status. "Sync Now" doesn't count finalized items among the conflicts any more; it says how many in the folder aren't the same as on this computer, which includes reviewed ones, ones with the same content, and a wrong PDF of an own record. The unused status `HistoryConflictAttention` stays unused: setting it would hide other conflicts and stop "Last synced".

### 11.5 Speed

Measured on a Mac with made-up data, a real database, a PDF of 180,000 bytes for every record, and the real History view (`tools/perf-benchmarks versions`; median of 5 to 15 runs; the times for screens include drawing without a real display and vary by about half):

| | 200 records, 40 versions | 1,000 records, 200 versions | 1,000 records, 1,200 versions |
|---|---|---|---|
| Count, first after a start | 13 ms | 35 ms | 202 ms |
| Count again: what opening Settings and the end of a sync add | 0.3 ms | 1.7 ms | 12 ms |
| Open History, first after a start (without this function) | 59 ms (50) | 113 ms (78) | 307 ms (81) |
| Open History again | 50 ms | 79 ms | 103 ms |
| Choose a date (without this function) | 143 ms (148) | 159 ms (152) | 187 ms (171) |
| Choose a version | 144 ms | 148 ms | 172 ms |
| Mark, until shown | 48 ms | 87 ms | 116 ms |
| After a sync, nothing new / one new version | 7 / 48 ms | 33 / 73 ms | 47 / 109 ms |

The lists are read, and the texts read and compared, off the screen's thread. Neither the count nor the list reads a PDF.

### 11.6 Tests

`FinalizedVersionReviewTests` (database, real sync, local folders), `FinalizedVersionReviewViewTests` (History and Settings), and a case in `Phase15ERealWindowLayoutTests` (real lists, keyboard, focus, both window sizes). All Stage 1 tests are unchanged. Of the cases for record numbers and Scheduled or Recovery, ten fail with the code of `b7f88cc`. Adapted: three tests of the History markup and seams, whose texts moved into the chosen entry and which now also fix the
four operations the new service may have; and the test that wanted "requires manual review" after a sync.

### 11.7 Limits

- Someone who opens neither History nor Settings isn't told. A mark in the sidebar is left for UI/UX WINS.
- Two computers with differently fresh prices really differ, and count.
- With several versions in the smallest window, the buttons are below the list of versions and need scrolling.
- "PDF not verified" can't say whether the file is damaged or belongs to another version.
- The mark belongs to the version, not to the reason. If the reason changes later, the mark stays: a version marked for its text isn't counted again when another date takes its record number, and one marked for its number isn't when its date gets a record with other text. History shows the new reason beside "Reviewed", but nothing calls attention to it. **Open for the owner**; remembering the reason would need a schema change.
- The mark is not shared: each computer is reviewed by itself.
- Repair of the shared folder and recovery after a lost database are **not** implemented (Stages 3 and 4). Not run on Windows or with a real OneDrive (Stage 5).

## 12. Maintenance

**Product specification:** Updated — §14.4, §16.4, §16.7, §22.7 (owner decisions of 2026-12-26 on Stages 1 and 2).

**Architecture documentation:** Updated — `docs/architecture.md`, `data-and-persistence.md`, `personal-sync.md`, `desktop-ui.md` (Stage 2); superseded statements marked in `docs/personal-sync-conflict-preservation.md`. No new dependency, no change of the shared files.
