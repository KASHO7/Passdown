# RC.17 GitHub release notes

Body of the GitHub prerelease **"Carowinds Operations v0.1.0-rc.17"** (tag `v0.1.0-rc.17`, prerelease, not latest).
Posted 2026-12-25T21:06:34Z with the owner's approval ([record](rc17-release-preparation.md) §10). The body is everything below the line.

---

# Carowinds Operations RC.17 — Reliability Update

This update makes saving, editing and synchronizing Passdowns more reliable. It has no new features.

## Fixes

- Text typed while Check Online runs is no longer lost.
- Changing the date during an online check can no longer save information to the wrong date.
- Text typed just before saving Early Ride Time is kept.
- Early Ride Time: Save and Remove change only the date or month named in the panel.
- Newer official prices and operating hours appear once your typing is saved or the Early Ride Time panel is closed, and a
  failed read is tried again.
- A Passdown that just arrived through Personal Sync is no longer silently overwritten.
- Changing dates, Create PDF and Copy are more reliable: the PDF and the copied text belong to the date shown.
- The database library was updated (Microsoft.Data.Sqlite 10.0.13). In rare cases the older version could make an online
  check or a save fail with an error.

## If an update is interrupted

If an update is interrupted and Carowinds Operations no longer starts:

1. Download the complete ZIP of the version you were installing, or a newer one, from the official release page.
2. Extract it into a new folder. Do not start the app from the old folder again.
3. Open Carowinds Operations from the new folder and check that your records and settings are there.
4. Double-click **Enable Automatic Refresh** in the new folder if you used it before.

Do not delete your existing data. If records are missing or the app still does not start, ask whoever supports this app
before you continue.

## Known issue

- Text typed at the same moment an operational note is being saved may be lost. Let the note finish saving before you
  continue typing.

## Compatibility

- **Update every computer that uses Personal Sync.** A computer that still runs an older version keeps the old problems.
- No database change from RC.11 through RC.16 (schema 18). The Personal Sync format is unchanged.
- Drafts, notes, History PDFs, prices, Placement, Personal Sync settings and appearance choice are kept.
- An installation of a LOCALTEST pre-release test build will not be offered RC.17 in-app; extract the ZIP instead.

## Install / update

- **From RC.16 (or RC.11 and later):** Settings → Application Updates → Check for Updates → Install Update → Restart and
  Install. The updater checks the signature and every file, and backs up the database first.
- **By hand:** download `Carowinds-Operations-0.1.0-rc.17-win-x64.zip`, extract to a new folder and run
  `Carowinds.Passdown.Desktop.exe`. Windows 11 x64; nothing else to install.
- SHA-256 (ZIP): `f4e8a4dd6282080e4ec1469ae7408356dbcb1c199359efb1ba7f4e15725807ad`
- The `.update.json` / `.update.json.sig` files are the signed update manifest used by the in-app updater.

## Verification

- Automated: 7,111 deterministic tests passed, 0 skipped; clean Release build, 0 warnings.
- Windows: the product owner checked the corrections and the recovery steps in local test builds (overall results).
  They also ran this RC.17 package on Windows; all 7 short checks passed. The RC.16 → RC.17 in-app update needs the
  published files and is checked right after publication.

Source commit: `c9c3980`. Prerelease, Windows x64 portable.
