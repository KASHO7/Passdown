# Finalized History: keeping other versions and their PDFs

Status: **Stages 1 to 3B are on `main` (pull requests 30, 31, 32 and 34; 34 merged on 2026-12-27, `b855b93`). Stage 4 (section 15) is implemented on the local branch `fix/sync-database-recovery`, not pushed.** Nothing of it is released or was run on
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

Files published under this computer's own number were skipped until Stage 4 (section 15). Counting, list, review, repair and recovery are Stages 2 to 4.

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
| 2 | Honest count, list of versions with their PDFs, "Reviewed" (`reviewed_at_utc`), differences only in the creation time apart from real ones | On `main` (pull request 31), section 11 |
| 3A | Notice and report what is wrong with the finalized files in the folder. Reads only | On `main` (pull request 32), section 13 |
| 3B | "Send Again", with files that match nothing kept first | On `main` (pull request 34), section 14 |
| 4 | Recovery after a lost database, with the recovered version beside an existing one | Implemented locally on `fix/sync-database-recovery` (owner approval of 2026-12-27), not pushed, section 15 |
| 5 | Validation on Windows and with a real OneDrive | Open; needs its own approval |

PDFs in the folder that match no version's declared checksum are kept in a local folder before they are replaced (section 14). That needed no schema change.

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
- The mark belongs to the version, not to the reason. If a new reason appears later, the mark stays and the version isn't counted again; History shows the new reason beside "Reviewed". **Accepted by the owner for RC.18 (2026-12-26);** drawing attention to it is a possible later consideration for UI/UX WINS. Remembering the reason would need a schema change.
- The mark is not shared: each computer is reviewed by itself.
- Repair of the shared folder and recovery after a lost database are **not** implemented (Stages 3B and 4). Not run on Windows or with a real OneDrive (Stage 5).

## 12. Maintenance

**Product specification:** Updated — §14.4, §16.4, §16.7, §22.7 (owner decisions of 2026-12-26 on Stages 1, 2 and 3A).

**Architecture documentation:** Updated — `docs/architecture.md`, `data-and-persistence.md`, `personal-sync.md`, `desktop-ui.md` (Stages 2 and 3A), `testing-and-performance.md` (3A); superseded statements marked in `docs/personal-sync-conflict-preservation.md`. No new dependency, no change of the shared files.

## 13. Stage 3A: checking the finalized files in the sync folder

Owner decisions of 2026-12-26: report only; a small local file remembers what was seen; files that are only in OneDrive are never downloaded for this; starting values 15 minutes, one automatic check an hour, 50 MB, 90 days; records of this computer that are only in the folder are a line of
their own; the missing manifest is examined before Stage 3B.

**Parts.** `HistoryFolderReader` is the only part that touches the folder; it can list and read, nothing else. `HistoryFolderCheckService` decides what to read and when. `HistoryFolderRules` works out the result from what is remembered, without file access. `HistoryFolderCheckStore` keeps the local file.
`HistoryFolderCheckPresentation` words the row in Settings and the line in History. The check never uses the services for the settings or the manifest, because those write a test file and can make a manifest, and never starts a sync.

Corrected on 2026-12-26 after the focused checks of `cdc4342` (owner's authorization of the same day): what shows that a file was in the folder, counted problems that ended when files went away, files as well as dates in the count, a list with pages, and one check at a time on the computer.

### 13.1 What is told apart

| Found | When | Counted |
|---|---|---|
| Record file missing | It was in this folder (below), and it isn't listed. The PDF is named too when it is gone as well | Yes |
| PDF missing | Its record file is there | Yes |
| Record file can't be used | Read completely; not valid, or not matching its own checksum or name | Yes |
| File empty | 0 bytes | Yes |
| PDF incomplete | Exactly the beginning of the original, which this computer has | Yes |
| PDF of another version | Checksum and size are those another known version declares. Its date and computer are named | Yes |
| PDF doesn't match | None of these. "Belongs to no version known here" only when all record files have been read | Yes |
| PDF without its record | An owner is named only by checksum, never by the file name | Yes |
| Another version of this computer's record | Valid, under its number, but not its record and not kept here | Yes |
| Can't be opened, too slow | However long it lasts, it isn't called damaged | No |
| Only in OneDrive, too large, newer format, not reached yet, changing | | No |
| In the folder but not on this computer | Under this computer's own number. The next sync takes it back (section 15) | No |
| Recorded as synced, never seen | The database says so, but the file wasn't there at the first check of this folder. Listed by date, not counted | No |
| Name without date or record | A `.json` or `.pdf` whose name can't be read. Listed by its name at the end; not checked | No |

**What shows that a file was in this folder:** a listing of a check (also when the file was only in OneDrive, not reached or unreadable), or the sync calling its record exchanged after the first check of this folder, which covers the record's files and the versions kept from other computers beside a record here. A version of which only the text could be kept doesn't say which folder it came from, so for it only a listing counts. It holds for one path and one identity. That a record is finalized here shows nothing, and neither does being called exchanged at the first check: after lost settings that may have been another folder. Such a record is listed as "Not seen here" until its file is seen, and it prevents "No problems found". After choosing a new folder the sync forgets what it exchanged, so nothing of the earlier folder is missed there.

The count is of dates and of files, every file once however much is wrong with it ("3 dates with a problem · 4 files"). It is apart from versions to review, sync conflicts, the sync status and "Last synced". A missing file is never called deleted.

### 13.2 When a problem counts, and when it ends

- Two looks at the same thing at least 15 minutes apart. For a wrong file each look reads it completely, and it must be the same content; for a missing one each look is a complete listing. "Check Again" doesn't shorten the wait.
- The interval is measured in time since the computer started, not with the clock. After a restart the new running time must itself reach 15 minutes.
- A look that fails is none. A file that changes while it is read says nothing.
- While a second look isn't possible (only in OneDrive, too large, a newer format), none is promised.
- One look that finds the file in order ends the problem. So does reading something else in its place, which is judged anew. **A file that goes away ends nothing**, and neither does a change that couldn't be read, or the same content written again. When a record file and its PDF were both missing and one comes back, the other stays counted.
- A counted problem that can't be checked at present stays counted and says "it can't be checked right now". If something else goes wrong with the same record, what was counted goes on counting beside it, unless both are about the same files.

### 13.3 What is remembered

`history-folder-check.json` in the local application data: the folder's path and identity, and for each file name its size, time, checksum, when it was read and, for record files, the declared identity; whether it was here; the records not found at the first check; problems seen; the last result. No texts, no PDFs. It is never synced and written by replacing it whole.

- It is valid for one path **and** one identity. With another folder or a new identity it starts empty; sync off hides it.
- If it is lost, damaged or can't be read, everything is checked again, and Settings says so. If it can't be saved, Settings says so. A file of a newer app version is left alone. History, "Reviewed" and the sync don't depend on it.
- It remembers what a file was, never that it is right. That is worked out each time.
- After lost settings the folder is usually the same one again, and so is what is remembered. If the folder was set up anew, Settings says for 30 days that what was in it before can't be checked.

- **One check at a time on the computer.** The instance that checks holds `history-folder-check.json.lock` from reading the local file until it is written. Another window doesn't check meanwhile: it says so, waits and shows that result, so nothing older can replace it. The system frees the lock when a process ends. It isn't the lock of the sync, which never waits for it.
- A write that was cut off leaves the earlier file. The unfinished one stays beside it and is never read.

### 13.4 Limits of a check

- At most 50 MB, and the bytes of failed tries count. The file tried longest ago comes first; second looks get at most half while others wait, so files that keep changing don't hold up the rest. A file over 50 MB (record files: the limit of the sync) is "too large to check".
- An automatic check follows a finished sync, at most once an hour; a second look at something suspicious may come after 15 minutes.
- An unchanged file (size and time) is read again after 76 to 90 days, and its result is no longer used after 100. **A change that keeps size and time can stay unnoticed until then.** This is no continuous supervision.
- Each file takes the turn of one transfer and gives it back after about 2 seconds at the latest (a listing after 4); the check waits while a sync runs, and closing doesn't wait for it.

### 13.5 What is shown

"No problems found" only when every file has a current result, nothing waits or can't be read, no file has a newer format and none was never seen; after a day it says "when last checked". A file that is now only in OneDrive has no current result, although it was read before. Otherwise "No problems in the files checked so far" with the numbers. The time shown is that of the result, not of the last try. If the folder can't be read, the last result stays with its time.
The list shows five dates first and then everything in pages of 100: counted dates first, then those waiting, not checkable and never seen, then files without a date. It stays when the folder can't be read. A date that comes only from a file name says so. History shows a line only while a problem is counted, and a note on the page of its date.

### 13.6 OneDrive

A folder that can't be listed within 4 seconds counts as unreadable; whether that is enough for a large OneDrive folder is to be measured on Windows. Windows marks files that are only in the cloud; those are not opened, and the mark is looked at again right before opening. Whether every program sees these marks at all times, which errors OneDrive gives, and how it behaves when stopped can only be checked on Windows (Stage 5). A OneDrive that has stopped without saying so isn't noticed.
The sync itself still opens files as before.

### 13.7 Measurements

On the Mac, local disk, synthetic 180 KB PDFs (`tools/perf-benchmarks folder-check`). Nothing here was measured on Windows or with OneDrive.

| | 200 records | 600 records, 60 versions | 1000 records, 1000 versions |
|---|---|---|---|
| Files in the folder | 400 | 1320 | 4000 |
| Checks until all was read | 1 (35 MB) | 3 (115 MB) | 7 (347 MB) |
| Longest check | 0.15 s | 0.23 s | 0.40 s |
| Again, nothing changed | 0.03 s, 0 bytes | 0.07 s, 0 bytes | 0.15 s, 0 bytes |
| After 5 changed files | 5 files read | 5 files read | 5 files read |
| Local file | 178 KB | 587 KB | 1.8 MB |
| Memory kept while the app runs | 2 MB | not measured | 22 MB |
| Sync with nothing to do, alone / beside a check | 48 / 90 ms | 117 / 200 ms | 340 / 565 ms |

Opening Settings takes about 10 ms longer with a result to show, and showing 100 dates 0.2 s.

Measured again after the corrections: with 4000 files a check takes about 0.05 s longer (unchanged 0.18 s, first 0.45 s), with 400 files 0.01 s. The sync, opening Settings and a page of 100 dates are as before. Taking the lock costs 0.02 ms.

`tools/perf-benchmarks folder-check-processes` runs real separate processes on one computer's files: 60 checks asked for by four processes never overlapped and none was lost; after 25 processes killed while checking the local file was usable and the next check free each time; the shared folder was unchanged. Run on the Mac only.

### 13.8 The missing `manifest.json` (corrected separately)

Found with synthetic folders and the sync as it was up to Stage 3A:

- If the manifest was missing once, the next sync wrote one with a new identity, forgot what was sent, and sent everything again. This replaced a PDF in the folder that didn't match, without asking, and a deletion that wasn't sent yet was lost, so the item came back.
- When the old manifest came back, everything was sent once more.
- Opening Settings, switching sync on or choosing a folder could write a new manifest too.

**Corrected (owner approval of 2026-12-26); on `main` since pull request 33 (2026-12-27, `02b495e`), released in RC.18.** An established folder without its identity pauses the sync; the user can restore a reliably known identity or decide about another one; an ordinary sync no longer replaces a PDF that doesn't match. Requirements: `AGENT_BUILD_SPEC.md` §16.4 "Identity of the sync folder"; implementation: [architecture/personal-sync.md](architecture/personal-sync.md). Tests: `SyncFolderIdentityTests`; 13 of its first 14 cases fail on `867de8d`, the other one is the new, empty folder.

Accepted limits:

- RC.17 and earlier still make new identities and start their numbers anew; a corrected computer then asks. If the earlier manifest returns by itself after that, there is no question, and an edit sent by the older computer in between can be taken for an old one. If a corrected computer and such an older one send the same item at the same moment, the older one can take the other version over without asking. All computers have to be updated together.
- A PDF that doesn't match stays, and its record is held back and named in Settings when it has to be sent again; repairing is section 14.
- Until the first sync after the update a computer doesn't know for certain which folder its identity is from. If the manifest is missing just then, it waits but can't restore.
- A second computer that chooses a folder of which OneDrive shows nothing at all yet takes it for a new one. When the other manifest arrives, it asks.
- "Use This Folder Again" doesn't bring back other files that are missing. After "Same Folder" the check of 13 starts anew, as for a folder set up anew.
- Two programs writing the manifest at the same instant can't be excluded entirely while a damaged file is replaced.
- Windows, OneDrive and Narrator: Stage 5. Placement Sync: when `main` is brought to its branches.

### 13.9 PDFs that don't match

Listing such a PDF doesn't preserve it. Decided on 2026-12-26: nothing that may be the only copy is removed by itself to make room, and a repair that can't keep such a PDF safely must refuse to replace it. Implemented with Stage 3B (section 14).

### 13.10 Tests and known limits

- Of 18 faults put into the first version on purpose, the tests found 17. The one not found switched off one of two safeguards that do the same; with both switched off the tests found it.
- If the settings are lost twice and another folder was used in between without a check there, a record can be called missing that was never in this folder.
- A counted PDF without a known record stays counted when it is removed by hand; there is no way to dismiss it.
- A PDF that went wrong only after its record file was gone isn't judged by itself.

### 13.11 Not part of 3A

The check repairs, sends, takes back and sets aside nothing. Recovery is Stage 4 (section 15); Stage 5 (Windows, OneDrive) is open, and so is the hanging print preview, a requirement for the validation of RC.18. The finalized History work is not complete.

## 14. Stage 3B: "Send Again", with files kept first

Owner approval of 2026-12-27. Baseline `02b495e`, on `main` since pull request 34. Not run on Windows or with OneDrive.

**Why together with the preservation.** Since 13.8 an ordinary sync no longer replaces a PDF that doesn't match. A repair is the only thing in the app that does, so keeping the old file is its first step.

### 14.1 What the user does

The row of 13.5 offers "Send Again…" for a date and "Send All Again…". Both only open a page that names every file: added, replaced with nothing lost, or made safe first; and the records that can't be sent, each with its reason. The button on that page is the confirmation. The result says for each record whether it was sent, refused or not finished. At most 100 records are sent at once; refused ones don't take their places. Nothing starts by itself.

### 14.2 What is repaired

Only records of this computer with a counted problem that is still there, whose text and PDF here match their own checksums.

| In the folder | What happens |
|---|---|
| Record file or PDF missing | Written, and only if nothing is there at that moment |
| Empty file; PDF that is exactly the beginning of the original (compared byte by byte) | Replaced |
| PDF whose checksum **and** size are those of a finalized record or version known here | Its owner's stored PDF is read and compared. If the version had none, it gets this one (`KeepAsync`). Then replaced |
| Any other PDF, also if its owner's stored PDF is damaged; record file that can't be used | The bytes go into the local folder (14.4), then replaced |
| Valid record that is another version, also if its record file has gone since the check read it; another version of the same record known here | Never |
| Record from another computer | Refused; the computer is named |
| Only in OneDrive, can't be read, too large, newer format, changed since the check | Refused |
| Sync off or paused, other folder or identity, no stored check, a check running | Nothing is offered |

When a record file is missing or unusable, its PDF is judged at the same time, because the check can't confirm anything about a PDF without a usable record (13.10). It is replaced only if the check had read exactly this content.

### 14.3 One record

`HistoryFolderRepairService` holds the lock of the check. Page and repair use the same judgement (`JudgeAsync`); if it differs from the confirmed one, nothing happens. For each record, in the turn of a transfer: list the folder and compare its identity; judge; make safe everything that must be kept; then for each file, PDF first, look at the folder and the file once more, write through `AtomicFileWriter`, read back and compare. The record file is built by the same code as in the sync. The sync state and History aren't touched; a sync afterwards sends nothing. A new check follows, after any check that is still waiting, and only that ends the counted problem.

Interrupted or failed at any step, the old content is still in the folder or was kept before, and the repair can be repeated. The report tells "not sent" (nothing written) from "not finished" (writing had begun).

### 14.4 Kept files

`KeptHistoryFiles`, folder `kept-history-files` in the local application data, never synced. The name is the old file name and the checksum; it says where a file was found, not whose it is, and such a PDF is never attached to a record. Written under a temporary name, flushed, read back, then named without replacing anything. The same content is kept once; an existing copy is read before it is trusted, and a damaged one stays beside the new one.

Limit 50 MB, counted from the files, so there is no index to lose. The app never removes anything there. Without room, or if keeping fails, the repair is refused. Settings names number, size and limit once there is a file, and "Show Kept Files" opens the folder; making room is up to the user.

### 14.5 Accepted limits

- Files are kept when they are repaired, not when they are found. Until then a PDF that doesn't match exists only in the sync folder.
- Between the last look and the replacement a moment remains in which OneDrive or an older app could write.
- Records from other computers can only be sent by these. A lost database is section 15.
- The database backups don't contain the kept files. **OPERATIONAL DATA BACKUP WINS must include `kept-history-files`.**
- A read that the system doesn't return from holds the repair up, as it does a sync.
- Windows file locks, OneDrive marks and Narrator: Stage 5.

### 14.6 Tests

`HistoryFolderCheckTests` (part `Repair`): every row of 14.2, an outdated page, changes and interruptions at every step, no room, a damaged kept copy, a batch with partial success, and a sync afterwards that sends nothing. `HistoryFolderRepairViewTests`: page, confirmation, results and wording. `Phase15ERealWindowLayoutTests`: by keyboard at both window sizes. Pictures: `FR-…` in `tools/visual-fixtures`.

The independent review of the first version (`f6d50cd`) found no way to lose a last copy, and four things that are corrected with tests: another valid version whose record file had gone could be replaced; the check after a repair was left out while another one waited; room was asked for although the PDF was safe with its owner; one test case didn't show what its name said.

## 15. Stage 4: after a lost database

Owner approval of 2026-12-27 (parts A to D, automatic). Baseline `b855b93`, branch `fix/sync-database-recovery`, local. Not run on Windows or with OneDrive.

**Cause.** The computer's number and the sync settings are files beside the database and usually survive it. Everything in the folder under the own number counted as "sent by me, nothing to do". So finalized records never came back; and a draft, note or Early Ride Time filled in again replaced its older file in the folder without a question. Both were reproduced before the correction, also for a database replaced by an older copy.

### 15.1 Finalized records

A file under the own number is skipped only if a record with its number is here. Otherwise it takes the ordinary import with all its checks: identity, text checksum, PDF checksum and size.

| Here | What happens |
|---|---|
| Date free | The record is in History again with its number, times and PDF. It counts as already sent and as this computer's: nothing is sent, and "Send Again" works for it |
| Date taken by another record | Kept as a version with its PDF, called "From this computer, earlier". The record in History stays |
| PDF missing or not the declared one | The text is kept as a waiting version; the record follows when the right PDF is there |
| Record number known with another text | Nothing; the check reports it (13) |

This needs no question because it only adds: History has no deletion.

### 15.2 Drafts, notes and Early Ride Times

`SyncVersions.IsUnknownOwnVersion` decides whether the database knows this computer's own file. It does if the number is one it noted as sent or taken back. While it holds another computer's version, a file made from that version is later and unknown. The count of edits is no proof. An unknown own file is treated like another computer's: taken over if nothing is here or the held version is an unedited earlier one, agreed if the same, otherwise the existing question. If the file's number was counted here too since, the user is asked even if the text looks unedited: an edit may have been undone. When a user rejects the local version of a conflict and the own file is exactly that version ("Keep This Device" had sent it before the app ended), its number is noted with the decision, so that case isn't asked again. Where RC.17 left it behind without a number, it is. A deletion in the folder is applied or asked about in the same way. `SyncRecordPublisher` uses the same rule before it replaces a file.

After a change of the folder nothing was lost. The numbers sent so far are carried along, so an edit made meanwhile replaces the own old file in a folder used before, as it did until now. A draft, note or Early Ride Time deleted while the other folder was in use doesn't come back from that file; the user is asked. `sync-config.json` keeps that (`OwnFilesMayBeDeleted`), because the first sync back may not see the file yet. It ends when a sync finds a new database; the finalization never ends it.

### 15.3 Automatic finalization

At a start, and in the daily scheduled run, past drafts are finalized without waiting for a sync. After a loss that could make a new record for a date whose original is still in the folder. `HistoryRecovery` prevents it without a new table: `sync-config.json` notes when the sync last recorded anything about a finalized record (`NewestHistoryStateUtc`). A database that knows only of earlier times isn't the one that did (`RecoverUntilUtc`).

- Dates that had ended by then aren't finalized automatically. **No time limit ends that**; the approved one-day limit isn't needed, because later dates can't be in the folder and are finalized as always, also without a sync.
- A complete sync ends it, except for dates with a file seen in the folder, by this sync or by an earlier check (13), whose record still isn't here (`RecoverDates`). Without a `history` folder nothing ends while records are known to have been sent.
- The drafts of these dates stay open for work and printing. The app has no button to finalize a date. With Personal Sync switched off they are finalized at the next start or daily run.
- After the sync, dates that turned out to have no original are finalized at the next start or daily run.
- A change of the folder clears what was noted for the old one, and the noted time with it. It doesn't count as a loss.
- Settings of RC.17 have no time. There, a database that knows of no finalized record waits for one sync.

### 15.4 What is said

The row of 13.5 says that records may be missing, how many dates were taken back, and which dates have files whose record couldn't be. Missing files are named only if they were seen in this folder (13). It always says beside the number that records which never reached the folder can't come back. "Sync Now" names the number taken back. A conflict with an own earlier version says so.

### 15.5 Accepted limits

- Only what had reached the folder comes back. "Reviewed" marks, kept files (14.4) and settings don't; that is OPERATIONAL DATA BACKUP WINS, as is a damaged database that keeps the app from starting.
- On a computer that has used several folders and never sent a finalized record, a new database isn't noticed: drafts, notes and Early Ride Times return after a question each instead of by themselves.
- The same questions come after an older copy that knows a finalized record, if the computer has used several folders before.
- If the finalization reads the database in the very moment of a folder change and the settings only after that sync has ended, it can take the change for a loss. The next complete sync ends that, and until then past dates wait. A record deleted under the other folder doesn't return through it (`OwnFilesMayBeDeleted`, 15.2). Reading the database twice would only move the gap to where a real loss is missed.
- "Use Other Device" and "Accept Deletion" read the record's file in the folder first. Without it they go on; a read that the system doesn't return from holds the decision up, as it does a sync.
- If "Save Edited Rides" was interrupted after its file was written and the other version is chosen then, the user is asked once more.
- An Early Ride Time entered again with the same rides in another order is sent once more.
- If the number is lost too, the records return as another computer's, as before, and "Send Again" refuses them.
- A question can appear where a file was replaced silently before: when the app ended between writing a file and noting it, and the record was edited since.
- The daily scheduled run and the check read the same settings file. If it can't be read for three seconds, sync counts as off for that run, as everywhere.
- An older copy restored while RC.17 settings are still in place isn't noticed for the finalization; its records are taken back all the same.
- RC.17 computers read and write as before. An RC.17 app used again on this computer drops the noted time; the next sync notes it anew.

### 15.6 Tests

`LostDatabaseRecoveryTests`: all four record types with a lost database and with an older copy, edited and not, answered both ways with a second computer, deletions, and a change of the folder and back. `HistoryFolderCheckTests` (part `Recovery`): finalized records, PDFs, a taken date, damaged files, repeated syncs, and the finalization before and after. `SyncReconciliationTests`: the rule itself. 30 cases fail on `b855b93`; the finalization cases fail when the waiting rule is taken out.

The independent review of the first version (`f86b092`) found three gaps, reproduced by nine failing cases and corrected: a record deleted under another folder could return with a later sync; a record taken back could not be sent after the folder had been confirmed as the same one; an undone edit in an older copy could replace a later file. Also corrected: a finished sync failed if the settings file couldn't be written, unreadable settings could end the waiting, and three texts said more than is known. Afterwards, by the owner's decision: the finalization could end `OwnFilesMayBeDeleted` by mistake and so let a deleted draft return; reproduced and corrected.
