# Phase 43S3 — Personal Sync and Placement Sync together

Status: **automated validation done on a Mac; two problems found and corrected. Windows owner validation accepted on 2026-12-21 (§6). Not tried on a real OneDrive.** Local test package built on 2026-12-21 (§5). Branch `feature/placement-insights`, reviewed source baseline `abb2b47` plus this change set. Started on the owner's go of 2026-12-21. Not pushed, merged, tagged, signed or published.

## 1. What was tested

Real services, coordinators, SQLite databases and files on simulated computers, each with its own copy of the folder. Copying files stands in for the cloud client; all data is made up. `Phase43S3IntegratedSyncTests` (16 cases) and two cases in `Phase43D4AShutdownTests`.

| Subject | Result |
|---|---|
| Both passes at the same time in one folder | Each writes only its own files; everything arrives; no conflict |
| Placement's files while Personal Sync cleans up its old temporary files | Untouched |
| Two computers that start the same empty folder at once | Nothing lost; one question about the draft that differs |
| Folder away, then back | Both say so, keep the edits and send them later (after correction 2) |
| Restoring a Placement backup | Personal Sync's files and work go on unchanged |
| Ending the app at random moments while both work, 36 times | Every file whole, every saved change arrives, no question |
| Ending between writing a file and recording it, for each record type | Sent again or recognized; no question |
| Both stuck on a file the system doesn't return | The app ends after about 2 seconds, not 4, for closing and for updating |
| Random edits, passes, deliveries, restarts, for 2 and 3 computers | No draft, note or Early Ride Time silently replaced; every placement present; all computers the same at the end |

## 2. What was found and corrected

1. **Two identities for a new folder.** Personal Sync and Placement Sync can both be the first to use a folder. Asked at the same moment, each wrote its own identity over the other's (four requests gave four). One of them then took the folder for a different one: Personal Sync forgot what it had already shared, which leads to needless questions. `SyncManifestService` now does this one at a time, so the second takes over the first one's identity. It holds for one running app, which is how both syncs run.
2. **A missing folder was made anew.** When the chosen folder was gone (OneDrive unlinked, folder moved, drive not there), Personal Sync created an empty one in its place, said "Up to date" and put edits where nobody would get them. Placement Sync would then see a different folder in place of an unavailable one. `SyncFolderValidator` now reports "Sync unavailable", as `docs/personal-sync-architecture.md` already said for a missing folder. Edits stay on the computer and go out when the folder is back. A missing `Carowinds Operations Sync` folder *inside* the chosen one is still created, as before.

Both existed in RC.16. With each correction undone temporarily, its tests failed.

**Older tests changed:** four test classes never created their sync folder and relied on the app to do so; their preparation now creates it. `RunAsync_SyncDisabled…` therefore checks that the folder stays empty instead of absent. `ValidateAsync_NewFolder…` tests an existing folder, and a new test covers the missing one. No other expectation changed. Two `Phase43D4CoordinatorTests` failed now and then on a busy computer, because their simulated clock returned before the coordinator had reacted; a request then came later than the test assumed and rightly got one more pass. The clock now returns after the reaction. The app was right and is unchanged there.

## 3. Left for Windows

No new checklist and no new step. The [existing 10 checks](windows-acceptance-phase43d4a.md) cover Placement Sync; they were done and accepted on 2026-12-21 (§6). Its earlier package (43D4A) doesn't contain 43S2 and 43S3; the checks now use the package of §5. Not covered by any test here: a real update installation, real OneDrive timing (Phase 43E), and Windows file locking for Personal Sync.

**Results (2026-12-21, on a Mac):** Release build 0 warnings, 0 errors. All deterministic tests: 7,886 passed, 0 failed, 0 skipped (7,867 before; 19 more). Repository guards: 31 of 31. After that run only the simulated clock in `Phase43D4CoordinatorTests` changed; its whole project was run again (1,717 passed). With the processor kept busy, the coordinator tests failed in 91 of 120 runs before that change and in none of 120 after it.

## 4. Still required before RC.17 is published

- ~~The postponed command and 10 checks, with a package that contains this work.~~ Done, accepted 2026-12-21 (§6).
- The release note of [Phase 43S2](phase43s2-personal-sync-lost-edit-repair.md) §3: update all computers together.
- The owner's go for each release step. Phase 43E has a [procedure](windows-acceptance-phase43e.md), authorized on 2026-12-21; no check has been run yet.

## 5. Windows test package (2026-12-21, on the owner's request)

| | |
|---|---|
| Built from | commit `139c325` with no change to a tracked file; `Build-PortableRelease.ps1 -LocalTestLabel RC17-Phase43S3-LOCALTEST -LocalTestVersion 0.1.0-rc.17-LOCALTEST.phase43s3` |
| Path | `artifacts/local-test/RC17-Phase43S3-LOCALTEST/LOCAL-ONLY-RC17-Phase43S3-LOCALTEST-win-x64.zip` (not committed) |
| SHA-256 | `eb729c52d02fa19e20e8d59765a5889d43728ea78020651f75760db0759f9233` |
| Files / size | 308 files; ZIP 78,535,552 bytes, 175,470,270 bytes extracted |
| Checks | Content validation of folder and ZIP, and the real-ZIP test, passed. The same 308 file names as the 43D4A package. Version and commit read from the packaged program. Published release ZIPs unchanged |
| Preview for the one command | `artifacts/placement-sync-preview/RC17-Phase43S3/Carowinds.PlacementSyncPreview.exe` (x64), `3fde418e618710456aeca98d1c6ccfaaef3592191bb587431f3d1e9a9a03b09e`; its `--check` exits with 0 on the Mac |

Unsigned, local-only, not a release. Run on Windows by the owner (§6). The public source version is still `0.1.0-rc.16`.

## 6. Windows owner validation (accepted 2026-12-21)

The owner's words: "Phase 43S3 Windows owner validation is accepted." Results were reported in chat; no program output was sent.

| Validation | Program | Result |
|---|---|---|
| *Previous:* engine check, x64 | 43D4A (`5355da7d…`), before 43S2 and 43S3 | 16 of 16 |
| *Previous:* engine check, native Arm64 | 43D4A (`9ee02950…`), before 43S2 and 43S3 | 16 of 16 |
| *Current:* automatic preview command | 43S3 preview (`3fde418e…`) | Exit code 0 |
| *Current:* the 10 application checks | 43S3 package (`eb729c52…`) | 10 of 10, no deviation reported |

**What this doesn't show.** The engine checks weren't repeated with the changed folder identity code. The 10 checks use Placement Sync in a local folder: Personal Sync, both syncs together, the folder identity and a missing folder weren't checked on Windows. Those are in the [43E procedure](windows-acceptance-phase43e.md).

**Product specification:** Updated — §16.4 (a missing sync folder), and the reference in §24A. After the Windows acceptance: status of §24A.9A.

**Architecture documentation:** Updated — `docs/architecture/personal-sync.md`, dated notes in `docs/personal-sync-architecture.md` §16B.6 and §16B.12. No change to dependencies, registrations, schemas, file formats or lifecycle order.
