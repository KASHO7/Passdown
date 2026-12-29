# Windows test procedure for Placement Sync (Phase 43D4A)

Status: **approved by the owner on 2026-12-21** (one automatic command and 10 checks). **Completed and accepted by the owner on 2026-12-21** with the 43S3 package. Next: the [two-computer OneDrive test](windows-acceptance-phase43e.md).

| Part | Result |
|---|---|
| Engine check, x64 (earlier, 43D4A program) | **Passed, 16 of 16** (owner, 2026-12-21). Not repeated since |
| Engine check, native Arm64 (earlier, 43D4A program) | **Passed, 16 of 16** (owner, 2026-12-21). Not repeated since |
| Preview by hand | Partial: it starts on Windows and seemed to work; no numbered step was reported. **Not passed**; replaced by the command below |
| Automatic command (43S3 preview) | **Passed, exit code 0** (owner, 2026-12-21) |
| The 10 checks (43S3 package) | **Passed, 10 of 10, no deviation reported** (owner, 2026-12-21) |

**New programs of 2026-12-21:** the app package and the preview were built again so that they contain the Personal Sync repair (43S2, 43S3). The steps are the same. Use only these; the 43D4A ones are superseded, not passed.

| Copy from the Mac | To |
|---|---|
| `artifacts/local-test/RC17-Phase43S3-LOCALTEST/LOCAL-ONLY-RC17-Phase43S3-LOCALTEST-win-x64.zip` | extract into `C:\PlacementSyncTest\App` |
| the contents of `artifacts/placement-sync-preview/RC17-Phase43S3/` | `C:\PlacementSyncTest\Tool-Preview` (replace what is there) |

*History:* the command and the 10 checks were postponed on 2026-12-21 and done later the same day. The working assumption made meanwhile is replaced by these results.

Use only test Windows accounts, made-up names and a local folder. No OneDrive, no real work data. Don't install any update the app offers.

## Automatic command

In PowerShell. The preview is a temporary test tool, not Carowinds Operations; it uses made-up data in a temporary folder.

```powershell
(Start-Process C:\PlacementSyncTest\Tool-Preview\Carowinds.PlacementSyncPreview.exe --check -Wait -PassThru).ExitCode
```

It should print `0`.

## The 10 checks, in the real app

**Setup.** Start `C:\PlacementSyncTest\App\LOCAL-ONLY-RC17-Phase43S3-LOCALTEST-win-x64\Carowinds.Passdown.Desktop.exe` in two test Windows accounts and move between them with **Switch user**. Each account acts as one computer. Create an empty folder `C:\PlacementSyncTest\Folder1`. Sync is in Settings → Placement Sync.

| # | Do | You should see |
|---|---|---|
| 1 | **Everyday use.** Account 1: in Settings, add one Supervisor and one Team Lead to the roster. In Placement, enter several names, change one, clear one, and try the Team Lead at Admissions One. Close and reopen | Names are right and the cleared one is empty. The Team Lead was refused. Placement Sync says Disabled |
| 2 | **Morning Message.** Copy it with the placement picture and paste it into Teams | It looks as it always has |
| 3 | **Turn sync on.** Account 1: choose `Folder1`, turn on, then **Cancel**. Turn it on again and confirm | Still off after Cancel; complete after confirming |
| 4 | **Second computer.** Account 2: turn on with the same folder and confirm | Account 1's names appear |
| 5 | **Changes arrive.** Account 2: change one name, clear another and wait 10 seconds. Account 1: **Sync Now** | Both changes arrive, and the cleared name stays cleared |
| 6 | **Typing is safe.** Account 2: change a name and wait 10 seconds. Account 1: change a different name, then at once start typing in a third field and leave the list open for 15 seconds. Pick a name | The other name arrives; your text and the list stay |
| 7 | **Conflict.** Turn sync off on both. Enter different names in the same field, and turn it back on. **Sync Now** on 1, 2, then 1. Choose a name under **Review conflicts**, then **Sync Now** on both | Both names are offered and nothing is chosen for you. Afterwards both accounts show your choice |
| 8 | **Save and close.** Account 1: change a name and close the app at once. Reopen it, then **Sync Now** on account 2 | It closes within a few seconds, and the name is on both |
| 9 | **Turn off and restart.** Account 1: **Sync Now**, turn sync off, and close at once. Reopen | Still Disabled, and all names are there |
| 10 | **Restore.** Account 1: **Placement backups…**, restore the oldest one | The earlier names return, sync stays off, and account 2 is unchanged |

No screen may stay stuck on a waiting message. **Report back:** what the command printed, and "all 10 fine" or the numbers that differed.

---

# For the record

## Programs used

| Program | SHA-256 |
|---|---|
| **App, to use:** `artifacts/local-test/RC17-Phase43S3-LOCALTEST/LOCAL-ONLY-RC17-Phase43S3-LOCALTEST-win-x64.zip` | `eb729c52d02fa19e20e8d59765a5889d43728ea78020651f75760db0759f9233` |
| **Preview x64, to use:** `artifacts/placement-sync-preview/RC17-Phase43S3/` | `3fde418e618710456aeca98d1c6ccfaaef3592191bb587431f3d1e9a9a03b09e` |
| App, superseded: `artifacts/local-test/RC17-Phase43D4A-LOCALTEST/LOCAL-ONLY-RC17-Phase43D4A-LOCALTEST-win-x64.zip` | `95f5896d799dd94b45746a80f3ba516454541b7e452f53b0f45a5e50adba0fde` |
| Engine check x64 `artifacts/placement-sync-check/RC17-Phase43D4A/` | `5355da7df52f0b1fdf491fbe79d063cdfd4f65f861774c73c217064d378b249d` |
| Engine check Arm64 `artifacts/placement-sync-check/RC17-Phase43D4A/arm64/` | `9ee0295064352488723f18ec9462299b395f3d4c75b9f7b24dbabdfeca0afcc1` |
| Preview x64, superseded: `artifacts/placement-sync-preview/RC17-Phase43D4A/` | `88d000c5ea6d0b7e49adbe986a793a4ab2bcb703bf3c40ff86c9e64dc1abccdf` |

The engine checks weren't built or run again. Since they passed, one thing they use has changed: the folder identity is now created one request at a time (43S3). None of the 10 checks looks at the identity, so its Windows check is in the [43E procedure](windows-acceptance-phase43e.md), checks 1 and 5.

The owner reported all results in chat; the programs' output wasn't sent. Checks 2, 3 and 10 of both runs answer the Windows failure of Phase 43D2B (8 of 9, twice).

## Owner decisions of 2026-12-21

1. One numbered procedure with the 43D4A programs. Gates A1, A2 and B with the 43D3A programs: *superseded, not passed*.
2. Steps 3–46 of that procedure (preview by hand, app with sync off and on; text in commit `04f4504`) are replaced by the command and the 10 checks: *superseded, not passed*.
3. Import keeps past Admissions One entries as written; today and later follow the eligibility rule. Present behaviour, confirmed.
4. Conflict notices stay in the app's screens and never become part of copied content. Present behaviour, confirmed.

## What covers the steps no longer done by hand

| Subject | Evidence |
|---|---|
| Blocked, partial or damaged files; killed synchronizations and restores; backup limits; combining locations; leftover files | Windows engine runs, x64 and Arm64 |
| Recovery without a usable backup | Windows engine runs; the command (passed) |
| Contradictory roles at Admissions One | The command (passed); automated on the Mac |
| Switching or losing the folder; editors open while changes arrive; date-specific notices; settings that can't be saved; keyboard use and layout of the sync screens | **Automated on the Mac, not run on Windows** |

The command prepares all 16 scenarios, finishes an interrupted restore, recovers without a backup and checks the refusal at Admissions One. It exits with 0 on the Mac (2026-12-21). It doesn't press every button the manual preview steps did.

## Still open after the 10 checks

- **Installing an update while changes wait:** the closing step is automated with a stand-in updater. A real installation needs a published update; the earliest is one installed from RC.17.
- **Actual OneDrive, and Personal Sync on Windows:** Phase 43E, [procedure](windows-acceptance-phase43e.md) authorized on 2026-12-21, no check run yet. The 10 checks use Placement Sync only.
