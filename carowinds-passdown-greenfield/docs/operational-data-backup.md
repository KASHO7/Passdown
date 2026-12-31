# Operational data backup and restore

Two double-click helpers in the Windows package. Approved by the owner on 2026-12-28; released in RC.18. The owner accepted the Windows check of 2026-12-28 (ten checks, made-up data) overall; single checks and what Windows reports about BitLocker were not confirmed separately. Product rules: `AGENT_BUILD_SPEC.md` §19.6. This is about the data on the operational computers; the backup of the development computer is in [storage-and-backup.md](storage-and-backup.md).

| File | Purpose |
|---|---|
| `packaging/windows/Back Up Operational Data.cmd`, `Restore Operational Data.cmd` | Start the script; no logic of their own |
| `packaging/windows/OperationalDataBackup.ps1` (in the package: `tools\`) | Everything else. Windows PowerShell 5.1, no installation, no administrator rights |

They also work without the app beside them: the two `.cmd` files with the `tools` folder are enough, for example to back up a computer that still has RC.17.

## Using them

**Back up:** weekly, before every update, after important changes. Close the app, connect and unlock the drive, double-click **Back Up Operational Data**, choose the drive, wait for **RESULT: OK - complete and checked**, eject the drive, keep it elsewhere.

**Test a backup:** **Restore Operational Data**, then "Test a backup". It copies the backup to a new folder in the user's folder and checks it. Delete that folder afterwards; it holds the same confidential data.

**Restore:** "Restore a backup for the app", then the case:

| Case | What to do |
|---|---|
| The same computer (damaged data) | Restore, open the app, Sync Now |
| Going back after a failed update | Only on the day of the update: restore the backup made right before it, then start the older version. Once a day has ended since, RC.17 could finalize it again; stay on RC.18 or newer |
| A replacement for a computer that will never be used with the app again | Restore, choose the sync folder again. The new computer takes over the identity |
| An additional computer | Don't restore. Install the app and switch on Personal Sync |

**Put back:** the same helper offers the data that an earlier restore set aside, also after an interrupted restore. Then don't open the app before the data is back. Folders named `Carowinds Passdown before restore …` and `Carowinds Passdown restoring …` beside the data folder are never removed by the helper.

**Keep** eight weekly backups and one per month for twelve months. Deleting old ones is always done by hand.

## The drive

- A USB drive for these backups only, not one that also holds signing keys or other private files.
- **BitLocker To Go** (right-click the drive in Explorer, *Turn on BitLocker*): encrypting needs Windows Pro, Enterprise or Education; every edition can unlock the drive. Alternative: a drive with built-in hardware encryption, or another encryption program the organisation approves. The helper shows what Windows says about BitLocker and asks for a confirmation if it can't tell.
- The **recovery key** belongs on paper in a safe place or in a password manager, never on the drive or only on the computer it protects. Try once to unlock the drive with it. Without password and key the backups are lost.

## How it works

- **Closed app.** No process of the app or its updater may run. While copying, the helper holds the app's own locks (`scheduled-refresh.lock`, `personal-sync.lock`) and the database against writing. A database journal left by a crash stops the backup: SQLite must first clean up in the app.
- **Content.** Everything in `%LOCALAPPDATA%\Carowinds Passdown` except `logs`, `backups` (the app's own database copies), `weather-cache.json`, `*.lock` and the database's empty side files. Unknown files are included, so Placement Sync's files will be too. A link stops the backup.
- **Check.** Files are written through to the drive, read again and compared by SHA-256; the database gets `PRAGMA integrity_check` and its rows are counted, through `winsqlite3.dll`, which is part of Windows. `backup-info.json` lists version, rows and all files, `backup-info.sha256` protects it. Only then `INCOMPLETE …` is taken off the folder's name.
- **Restore.** The copy is prepared and checked beside the data folder; then two renames put it in place, the first of which sets the present data aside. If the second fails, the present data goes back.
- **Older data.** The app notices an older database by comparing it with `sync-config.json` (`HistoryRecovery`). A complete older folder has both at the same age, so nothing would be noticed and an unfinished text could be finalized again in the original's place. The helper therefore sets `RecoverUntilUtc` in the restored `sync-config.json` to the time of the restore: the app then leaves past dates open until one complete sync. RC.17 doesn't know this entry.

## Tests

`OperationalDataBackupTests` and `HistoryFolderCheckTests.Backup.cs` run the real script with PowerShell and the app's real database, finalization rules and sync; without PowerShell they are skipped.

## Limits

- Changes made after the backup return only if Personal Sync had sent them. With sync off in the backup, past dates are finalized from it as it is; the helper warns before the confirmation.
- The integrity check finds a damaged database structure, not a wrong byte inside a text or PDF that was already wrong before the backup.
- Windows may answer the check of the copy from memory instead of the drive. A test restore after connecting the drive again really reads it.
- Whether two drive letters are the same physical disk isn't recognised.
- A power loss during a restore was not tried. By design the present data is complete at every moment, in its place or set aside.
- Placement: its files are copied like all others. A restored older state is recognised by Placement Sync: it stops and asks for a comparison instead of publishing old values (`Rc18DataSafetyTests`, 2026-12-29, real helper with made-up data on the Mac; not yet on Windows).
