# Two-computer OneDrive test (Phase 43E)

> **For RC.18:** use the combined RC.18 test package from the [RC.18 plan](windows-validation-rc18.md), not the older one named below. No check has been run.

Status: **authorized by the owner on 2026-12-21 ("Authorize 43E"). No check has been run yet.** Package SHA-256 `eb729c52d02fa19e20e8d59765a5889d43728ea78020651f75760db0759f9233`, built from `139c325`; no application code has changed since. Five checks, about an hour, most of it waiting for OneDrive.

## Before you start

- **Two Windows computers** (a virtual machine counts as one), here **A** and **B**. Use a test Windows account on each.
- **OneDrive** signed in to the same account on both, best a test account. In it, one new empty folder `Passdown43E`, shared with nobody. Never the folder you use for work.
- **The app you already tested,** `LOCAL-ONLY-RC17-Phase43S3-LOCALTEST-win-x64`, on both. No new package. Don't install any update it offers.
- **Made-up names and text only.** Use dates a few weeks ahead.
- **"Wait"** below means: the app shows no pending changes, the OneDrive icon on both computers says it is up to date, then **Sync Now** under Personal Sync and under Placement Sync on the receiving computer.

**Stop and tell me** if a name or text is lost, is replaced without asking, or comes back after you cleared it. Leave the folder as it is.

## The five checks

| # | Do | You should see |
|---|---|---|
| 1 | **One shared folder, one ID.** On A, in Settings: choose `Passdown43E` under Personal Sync and enable it. Choose the same folder under Placement Sync, enable it, compare and confirm. Wait until `Passdown43E` has arrived on B, then do the same on B. Run the command below on both. Close and reopen the app on both | The command shows **one line, with the same ID on A and B**. After reopening, neither sync asks you to confirm the folder again |
| 2 | **Everyday use, both ways.** On A: add a roster person and a placement, an Operational Note, and some text in a Passdown. Wait. On B: change the note and the Passdown text, change one placement and clear another. Wait | Everything arrives each time, the cleared name stays cleared, and there is no conflict |
| 3 | **Both change the same thing while apart.** Pause OneDrive on both. On A and on B, enter different text in the same note and in the same Passdown field, and different names in the same placement. Wait 10 seconds, then resume OneDrive on both and wait. Settle each conflict where it appears, and wait again | Each of the three is asked about on at least one computer, and nothing is replaced without asking. Afterwards both show your choices |
| 4 | **Close early, and files kept online only.** On A: change a note and a placement, and close the app at once. Reopen it and wait. On B: close the app, right-click `Passdown43E` → **Free up space**, and reopen the app. Wait | A closes within a few seconds. Both changes reach B, and nothing is missing on B |
| 5 | **The folder goes missing.** On A: pause OneDrive, close the app, and rename `Passdown43E` to `Passdown43E-away`. Reopen the app, and change a note and a placement. Look in OneDrive for a new `Passdown43E`. Close the app, rename the folder back, reopen the app, resume OneDrive and wait | While it is away: Personal Sync shows it is unavailable, Placement Sync says **Destination unavailable**, and **no new `Passdown43E` appears**. Afterwards both changes reach B. Run the command again: still one line, with the same ID as in check 1 |

**Command for checks 1 and 5** (PowerShell; it only reads):

```powershell
Get-ChildItem "$env:OneDrive\Passdown43E\Carowinds Operations Sync\manifest*.json" | Select-String '"SyncSpaceId"\s*:\s*"[^"]+"' | ForEach-Object { $_.Filename + '  ' + $_.Matches[0].Value }
```

OneDrive may add files with a computer's name in them during check 3. That is expected, but not for `manifest`. Leave them there.

**Report back:** "all 5 fine", or the numbers that differed and what you saw. Also whether the ID was the same in all three places.

**Afterwards:** turn both syncs off on both computers. Keep `Passdown43E` until the results are recorded.

---

# For the record

## How this covers the changed folder ID code

Phase 43S3 changed two things ([record](phase43s3-integrated-sync-validation.md) §2). The Windows engine checks passed before that change, and no later check looked at the ID.

| Changed behaviour | Windows evidence from this procedure |
|---|---|
| The second sync takes over the first one's ID (`SyncManifestService`) | Check 1: one `manifest` file, the same ID for both syncs and both computers, no new confirmation after a restart |
| A missing folder is unavailable and never created (`SyncFolderValidator`) | Check 5: no new folder, both syncs say so, the ID is unchanged afterwards |

**Not provable by hand:** both syncs asking for a new ID in the same instant. That stays covered by the automated test on the Mac (four requests at once, 40 rounds). The turn-taking itself has no Windows-specific part.

**Known limit:** the turn-taking works within one computer. Two computers that start the same empty folder before OneDrive has connected them can each make an ID. So check 1 sets up A first, and the RC.17 instructions should say the same.

## What it replaces

It replaces the longer lists in [Phase 43C](phase43c-placement-personal-sync-architecture.md) §16 and [Phase 43D4A](phase43d4a-placement-sync-integration-safety-corrections.md) §24 (authorized by the owner on 2026-12-21). Personal Sync is now in the same folder instead of off or elsewhere, because that is the combination 43S3 changed.

**No longer done by hand on a real OneDrive:** combining locations, roster conflicts, Admissions One after contradictory roles, backup and restore, a copied folder, Early Ride Time, finalized History, turning off during a pass, and an RC.16 computer in the same folder. They are covered by automated tests, some also by the Windows engine checks and the 10 checks on a local folder. For RC.16, the release note to update all computers together stays required.

**Not covered at all until RC.17 exists:** installing a real update while changes wait.
