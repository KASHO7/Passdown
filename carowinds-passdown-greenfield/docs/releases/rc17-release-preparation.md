# RC.17 release preparation — 0.1.0-rc.17

Date: 2026-12-25 · Local branch `release/0.1.0-rc.17` · **Release source commit `c9c3980`**
(`c9c398074377b9b757b1aec5c0353a6e4465cce7`). Built locally on the macOS build host.
**Published 2026-12-25T21:06:34Z as a GitHub prerelease** (§10); RC.16 → RC.17 update on Windows passed (owner, §11); **release
cycle complete, RC.17 is frozen** (§12). §1–§9 record the preparation as it stood before publication.

**Publication: NOT AUTHORIZED** (at that time; authorized later, §10). The owner approved the scope and number (2026-12-25), step A (version, What's New, packaged
guides), the database library update with the two test changes, and step B (unsigned package, including the key scan). Nothing is pushed,
signed, tagged or published.

Product specification: Reviewed — no changes required (§22 already requires that manual information is preserved and stale results do not
replace the current date). Architecture documentation: Updated (`architecture/data-and-persistence.md`, database library).

Result values: **PASS** (build-host check) · **OWNER, OVERALL** (owner statement about Windows without results per step) · **NOT RUN**.
Claude ran no Windows test.

## 1. Scope (`v0.1.0-rc.16..c9c3980`)

| Area | Source | In the app? |
|---|---|---|
| Passdown text loss, wrong date, Early Ride Time date and month, official data refresh, Personal Sync overwrite | PR #22; [record](../passdown-text-loss-fix.md) | Yes |
| Database library Microsoft.Data.Sqlite 10.0.11 → 10.0.13 | `c9c3980` | Yes |
| Version, What's New, packaged guides, notices | `d2bf36e`, `c9c3980` | Yes |
| Flush switch used only by tests; the app always flushes | PR #15 | Yes, no change in behavior |
| Signing tool refuses a key inside a Git folder | PR #23 | No |
| Test runner, package check speed, test limits, fingerprint tool | PRs #13, #17–#21 | No |

Not in RC.17: Placement Insights, Placement Sync, the separate Personal Sync History correction, PR #16, any audit cleanup. RC.18 is
provisionally kept for the Placement release.

## 2. The library update

The first full run, on `d2bf36e`, failed 2 of 7,109 tests. Both causes were found before the package was built:

- **Database library.** 10.0.11 could lend one pooled connection to two operations that opened at the same moment (dotnet/efcore issue
  39008, corrected in 10.0.13); one of them failed with "cannot start a transaction within a transaction". Reproduced with the app's
  connection code: 16 cases in 78,150 rounds with 10.0.11, none in 78,169 with 10.0.13. RC.16 contains the older library. Loss of stored data was neither
  seen nor excluded. SQLite stays 3.53.3; `e_sqlite3.dll` is byte-identical to RC.16's.
- **A test, not the app.** `PdfAndCopy_WhileTheNewDateIsStillLoading…` could run view-model code on several threads. On one thread, as in the app,
  20,000 of 20,000 runs were correct. `UiThreadPump` now keeps one thread.

Independent review of `c9c3980`: nothing consequential.

## 3. Compatibility with RC.16

| Contract | Result |
|---|---|
| SQLite schema 18, migrations, `Infrastructure/Storage` source | unchanged |
| Personal Sync envelope 1, draft payload 4, finalized snapshot 2 | unchanged |
| `appsettings.json`, channel, trusted key, updater source, packaging and content rules | unchanged |
| Outside connections | unchanged |
| Dependencies | Microsoft.Data.Sqlite 10.0.13 (MIT), SQLitePCLRaw 2.1.13 (Apache-2.0); no other change |
| Computers that share a Personal Sync folder | must all be updated; RC.16 keeps the old problems (in the notes) |

A `0.1.0-rc.16-LOCALTEST.*` build sorts above RC.17 and is never offered it (pinned by tests).

## 4. Automated validation (fresh clone of `c9c3980`, macOS, Release)

Clean build 0 warnings. Domain 521, Application 1,608, Infrastructure 1,580, Documents 715, UI mixed 2,405, run-alone classes 35 + 171 + 2 + 7 + 4 + 63:
**7,111 passed, 0 failed, 0 skipped.** Live website tests: NOT RUN (opt-in).

## 5. Package

| | |
|---|---|
| File | `Carowinds-Operations-0.1.0-rc.17-win-x64.zip`, unsigned, local, read-only |
| Size, files | 77,436,848 bytes; 307 files; 172,804,970 bytes unpacked; one top folder |
| SHA-256 | **`f4e8a4dd6282080e4ec1469ae7408356dbcb1c199359efb1ba7f4e15725807ad`** |
| Source | fresh clone of `c9c3980`, clean; `Build-PortableRelease.ps1` without a label, PowerShell 7.6.10 |

| Check | Result |
|---|---|
| Content validation of folder and ZIP; real-ZIP test; archive test | PASS |
| Version `0.1.0-rc.17+c9c3980…` in all six app libraries and both programs; both are 64-bit Windows programs | PASS |
| Same 307 file names as RC.16. 17 files differ: 12 of the app (libraries, programs, `deps.json`, two guides), four of the database library, the notices | PASS, all explained |
| Packaged guides and notices equal the source; What's New present once | PASS |
| No database, key, log, PDF, manifest or Placement, roster, message or weather data file; no private path | PASS |
| `LOCALTEST` only in one sentence of the tester guide that explains test builds | PASS |
| Key scan, 16-byte parts of the owner's key file in three forms, with the owner's approval | 0 of 307 files |
| Earlier artifacts: 22,520 files read again | unchanged |

## 6. Signing rehearsal (throwaway key, deleted afterwards)

VERIFIED with the throwaway key; UnknownKey against the trust lists of RC.17 and RC.16; InvalidSignature after changing the version and after changing the package
hash. Package name, size and hash and all 307 entries recomputed from the ZIP: 0 mismatches. Production signing: **NOT RUN, not authorized.**

Manifest values: format 1, `0.1.0-rc.17`, `release-candidate`, `win-x64`, title "Reliability Update", notes = the text of the bundled What's New.

## 7. Windows evidence

| Item | Result |
|---|---|
| Text-loss corrections, test package from `a4e24b5` (same app source as `main` before this branch) | OWNER, OVERALL ("all is fine", 2026-12-25) |
| Recovery after an interrupted update, test versions from `df8bd71` | OWNER, OVERALL ("all fine", 2026-12-25) |
| Package check with Windows PowerShell 5.1 | OWNER, passed (2026-12-25) |
| RC.17 ZIP itself, with the new database library | OWNER: "All 7 passed" (2026-12-25), the short check below |
| RC.16 → RC.17 in-app update | NOT RUN (needs publication) |

The short check of the RC.17 ZIP: starts, with data saved before; About shows `0.1.0-rc.17 (c9c3980)`; a saved Passdown is there after a restart;
typing during Check Online stays; Check Online followed by Next Day shows the new date's fields; Create PDF and Copy use the date on screen; two more
restarts. The Windows version, and whether the earlier data came from RC.16, were not reported.

Limits of the recovery check: no real power loss, not the app's own download, no database migration; no results per step.
Real OneDrive was not part of any check.

## 8. Known defects and follow-ups

- **High priority: operational notes.** Text typed during the very short save of an operational note can be lost. Not corrected; the precaution is in
  What's New, the tester guide and the GitHub text. Its correction needs its own approval.
- Limits of the text-loss corrections: end of the [record](../passdown-text-loss-fix.md).
- Microsoft.Data.Sqlite can keep a connection whose rollback failed (dotnet/efcore issue 39082). Known upstream, not in 10.0.13; not observed here.

## 9. Blockers and next steps

No blocker found. Each needs its own approval: C accept ZIP and record · D push and pull request · E merge · F freeze and sign · G tag · H draft
on GitHub · I publish · J closure with the owner's RC.16 → RC.17 update result.

## 10. Publication (2026-12-25)

The owner approved each step separately, with its exact values: C to I.

| Step | Evidence | Result |
|---|---|---|
| D push and pull request | `release/0.1.0-rc.17` at `98a9a75`; [PR #24](https://github.com/KASHO7/Passdown/pull/24). Before it: `main` at `df8bd71`, no RC.17 tag or release | PASS |
| E merge | merge commit `89c3708`; content identical to `98a9a75` | PASS |
| F freeze and sign | ZIP copied unchanged and read-only; signed with `carowinds-release-1`; VERIFIED with the trust lists of RC.17 and RC.16; altered version and altered hash → InvalidSignature; 307 entries recomputed, 0 mismatches | PASS |
| G tag | annotated `v0.1.0-rc.17` (object `8b43967`) → `c9c3980`; only this tag pushed | PASS |
| H draft | three files, downloaded again and identical; text equal to `rc17-release-notes.md` below its header | PASS |
| I publish | [Carowinds Operations v0.1.0-rc.17](https://github.com/KASHO7/Passdown/releases/tag/v0.1.0-rc.17), prerelease, not latest | PASS |
| Public files | all three downloaded without signing in: identical; signature VERIFIED with RC.16's trusted key; real-ZIP test | PASS |
| Update discovery (the app's own code, nothing installed) | RC.16 and RC.15 are offered RC.17; RC.17, `0.1.0-rc.16-LOCALTEST.pr22` and an RC.17 LOCALTEST version are up to date | PASS |
| Earlier releases and artifacts | RC.16 files on GitHub and all earlier local files unchanged | PASS |

| File | Bytes | SHA-256 |
|---|---|---|
| `Carowinds-Operations-0.1.0-rc.17-win-x64.zip` | 77,436,848 | `f4e8a4dd6282080e4ec1469ae7408356dbcb1c199359efb1ba7f4e15725807ad` |
| `….update.json` | 53,072 | `f1b2331a3a0c3bc98b4b49cef11f3204813cdde085660c0db44425b2d9e6d449` |
| `….update.json.sig` | 206 | `3e1f36a35e04d4a8a5b8ff90f1dbb3904538db37f2ef0869ac6339eff7c46b92` |

## 11. Later sign-off: RC.16 → RC.17 update on Windows (owner, 2026-12-25)

The owner reported "All 10 passed" for the ten-step checklist, which starts from the published RC.16. Claude did not run or observe the update.

| # | Check | Result |
|---|---|---|
| 1 | RC.16 finds `0.1.0-rc.17`, "Reliability Update", without a signature warning | OWNER, passed |
| 2 | Notes show the fixes, interrupted update, known issue and compatibility | OWNER, passed |
| 3 | Install Update, Restart and Install; the app opens again | OWNER, passed |
| 4 | What's New shows RC.17; About shows `0.1.0-rc.17 (c9c3980)` | OWNER, passed |
| 5 | Passdown, History, appearance and sync settings kept; no database message | OWNER, passed |
| 6 | A `pre-update-0.1.0-rc.16-to-0.1.0-rc.17` backup exists | OWNER, passed |
| 7 | A change is still there after a restart | OWNER, passed |
| 8 | Check Online and Create PDF work | OWNER, passed |
| 9 | Sync Now with an empty test folder; no Placement or Morning Message file in it | OWNER, passed |
| 10 | Checking again reports up to date | OWNER, passed |

Not reported: the Windows version and the kind of test computer. Not tested: updates from RC.15 or older inside the app, refused or interrupted downloads of this release,
going back to RC.16, real OneDrive, a real power loss, Narrator, display scaling and printing.

## 12. Closure

RC.17 is **complete and frozen**: no file is rebuilt, signed again or replaced, and the tag is not moved. Corrections ship as `0.1.0-rc.18` or later.

Open, each with its own approval: the operational-note text loss (high priority, §8); bringing the text-loss corrections and
Microsoft.Data.Sqlite 10.0.13 into the Placement work before RC.18.

Product specification: Reviewed — no changes required. Architecture documentation: Updated (release state only).
