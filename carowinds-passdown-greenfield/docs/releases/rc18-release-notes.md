# RC.18 GitHub release notes

Body of the GitHub prerelease **"Carowinds Operations v0.1.0-rc.18"** (tag `v0.1.0-rc.18`, prerelease, not latest).
**Not posted.** Each step needs the owner's approval ([record](rc18-release-preparation.md)). The body is everything below the line.
Before posting, the line about the check of this exact package is brought up to date with the owner's result and shown again.

---

# Carowinds Operations RC.18 — Placement and Reliability Update

This update adds Placement Insights and Placement Sync, and protects your text, History and synchronized data better.

## Before You Update

- Make a backup of every computer first: use Back Up Operational Data in the folder of this version, and test it with Restore Operational Data.
- Save everything, close open editors and leave the app alone while it updates. The older version can't protect unsaved text during this one update.
- Update all computers that share a sync folder together.

## New

- Placement Insights shows who was placed where before today, by people, locations, matrix and gaps. These are planned placements, not attendance.
- Placement Sync can share placements and the roster between your computers. It is off until you turn it on in Settings. The shared files hold names as readable text.
- History shows when another computer finalized a different version of a day, and keeps the different versions, with their PDFs when available.
- Settings checks the finalized files in the sync folder and can safely send missing or damaged ones again when they are eligible.
- Two helpers in the app's folder back up and restore your operational data and the app's saved settings.

## Fixes

- Text typed while an operational note is being saved is no longer lost.
- Personal Sync asks before another computer's version replaces yours, and keeps a waiting version until you decide.
- After a lost database, finalized records in the sync folder come back, and past days are not finalized again before that.
- An update is postponed while something is unsaved, and Not Now cancels it. This works for updates started from this version on.
- Closing the app asks first when Placement, roster or other text could not be saved.
- Today's park hours are checked every 30 minutes while the app is open, and hours already known are kept when a check fails.
- Placement keeps names picked from the suggestions, and saving one field no longer replaces the others.
- Printing uses much less memory.

## Good to Know

- A new note that was never saved, a price in the small price window and a time you are still typing are not kept when you close them or the app.
- An early closing appears only once Carowinds publishes it. Otherwise enter the hours by hand.

## Compatibility

- This version changes the database once. It first saves a checked copy in the backups folder. Version rc.17 and older can't open the database afterwards.
- Going back means restoring a backup. Everything changed after that backup is then missing.

Your drafts, notes, History PDFs, prices, Placement, Personal Sync settings and appearance choice are kept.

## Install / update

- **First, on every computer:** download `Carowinds-Operations-0.1.0-rc.18-win-x64.zip` and extract it into a separate, new folder. RC.17 does not
  contain the backup helpers, so close the app and double-click **Back Up Operational Data** in the new folder, then test the backup with **Restore
  Operational Data**. Do not open the app in the new folder yet.
- **From RC.17 (or RC.11 and later):** save everything and close open editors. Then Settings → Application Updates → Check for Updates → Install Update →
  Restart and Install.
- **By hand:** after the backup, run `Carowinds.Passdown.Desktop.exe` from the new folder. Windows 11 x64; nothing else to install.
- An installation of a LOCALTEST pre-release test build of RC.17 or RC.18 will not be offered this version in-app; extract the ZIP instead.
- SHA-256 (ZIP): `9bf008eefe68e718b4ac21b0fd0bb7bf7dbad4d637b3fcebaede2bcea972e483`
- The `.update.json` / `.update.json.sig` files are the signed update manifest used by the in-app updater.

## If an update is interrupted

Download the complete ZIP again, extract it into a new folder and open Carowinds Operations from there. Do not start it from the old folder and do not
delete your data. If records are missing or the app does not start, ask whoever supports this app before you continue.

## Verification

- Automated: 8,874 deterministic tests passed, 0 skipped; clean Release build, 0 warnings.
- Windows: the product owner performed all 15 scenarios of a combined check with an unsigned test build of the same application code, including two
  computers with OneDrive. Overall result: "It works". Results of single scenarios were not reported.
- This exact package: a short Windows check by the product owner is pending.
- The RC.17 → RC.18 in-app update is untested until publication, because it needs the published files. It is checked right after.

Source commit: `0b636a1`. Prerelease, Windows x64 portable.
