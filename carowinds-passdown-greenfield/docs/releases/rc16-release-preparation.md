# RC.16 release preparation — 0.1.0-rc.16

Date: 2026-12-11 · Branch `feature/admissions-placement` · **Release source commit `50b908d`**
(`50b908dff58813983ec709116c2f24ec64b2bdda`). Built locally on the macOS build host. **Published 2026-12-12T03:38:54Z as a GitHub prerelease** (§21); genuine
RC.15 → RC.16 Windows updater acceptance passed (owner-confirmed, §22); **release cycle complete — RC.16 is frozen**
(§23). §1–§20 record the preparation as it stood before publication.

Publication authorization: **NOT AUTHORIZED.** The owner asked to "Start RC.16 release preparation" (2026-12-11). As for
RC.15, that covers versioning, What's New, packaged guides, release notes, the unsigned staging package, signing
readiness and the updater plan. It does not cover push, merge, tag, GitHub release, asset upload, production signing,
a public manifest change or key rotation.

Product specification: Updated — status sentences only (§4.4 and the §24.1 / §24A.1 / §12.1 status lines record overall Windows acceptance and the prepared, unpublished RC.16 candidate); no requirement changed.
Architecture documentation: Updated — status only (`docs/architecture.md` release state, `docs/architecture/updates-and-release.md` record link); no dependency, DI, state, data-contract, retrieval, persistence, sync, PDF, lifecycle, threading, configuration, security, updater or packaging-script change.

Result values: **PASS** (automated or build-host check) · **OWNER-ACCEPTED ON WINDOWS** (owner statement) ·
**NOT EXECUTED** · **NOT AUTHORIZED** · **PENDING**. Claude ran no Windows test.

## 1. Executive summary

RC.16 = RC.15 + Admissions Placement (Phases 40–40E, with the Admissions Roster) + the new Morning Message (Phase 39)
+ Print Shows (Phase 41A) + Season Pass named options and official-checkout renewal prices (Phase 41B) + Phase 42A
screen corrections. Version `0.1.0-rc.16` (FileVersion `0.1.0.16`). The production-mode portable ZIP was built from a
pristine clone of `50b908d`: 307 files, 77,426,494 bytes, SHA-256
`e866bec8d4654e9e9a353eb9cbd45c7dc7d00263bdceccf62a3c55381b0020eb`. Script validation, the real-ZIP test and an
isolated throwaway-key signing dry run pass. The full deterministic suite passes (7,024). No schema, sync, draft,
snapshot, updater, signing-tool, trusted-key, dependency or packaging-script change. No release blocker found. Not done,
by design: production signing, manifest, publication and the genuine RC.15 → RC.16 Windows update.

## 2. Scope of release (Git history `19cbf8b..50b908d`; detail in `docs/rc16-development-closeout.md` §3)

| Area | Commits | User-facing? |
|---|---|---|
| Repository hygiene (Phase 38A) | `d6a8efa`, `f90346a` | No |
| Morning Message (Phase 39; new implementation, retired Builder not restored) | `df60b38` and parts of `3378235`, `63290e4` | Yes |
| Admissions Placement (Phases 40, 40C), roster / Week / performance (40D), picture (40E) | `3378235`, `63290e4`, `7f36f54`, `841f0de` | Yes |
| Print Shows (Phase 41A) and its follow-up tests/records | `e3913e3`, `646c032`, `1725350`, `fe6b428`, `8a8ecc2` | Yes |
| Phase 42A UX-01/02/03/05 | `10439c3`, `7c78092`, `ada86cd`, `70247c7`, `92680d6`, `72f46c8` | Yes |
| Season Pass named options and checkout renewals (Phase 41B) | `85e3cce` | Yes |
| Claude file untracking, guards, test root-marker fix, close-out and housekeeping records, Phase 42 audit | `d76eee2`, `95f66a4`, `2227524`, `5bf15ac`, `bce68e7`, `af24841`, `1433a55` | No (repository only) |
| RC.16 version and bundled What's New | `c5fb188` | Yes (About, What's New) |
| RC.16 tester guide and portable README | `50b908d` | Packaged text |

Not new in RC.16: Weather, PDF Weather Outlook and post-closing pricing retention (RC.15). Not in RC.16: Manager
workflow (deferred), Morning Message synchronization (retired), Phase 42 audit items other than UX-01/02/03/05
(deferred), Placement or roster synchronization, Placement on the Passdown PDF.

## 3. Owner acceptance evidence

| Item | Evidence | Result |
|---|---|---|
| Phase 42A, `RC16-Phase42A1-LOCALTEST` (SHA-256 `f5fe952f…0cb4`, from `92680d6`; the latest integrated build) | Owner: "everything works" | **OWNER-ACCEPTED ON WINDOWS** (overall) |
| Admissions Placement (40D/40E; `RC16-Phase40D1`/`40E1-LOCALTEST`) | Owner: works on Windows | OWNER-ACCEPTED ON WINDOWS (overall) |
| Season Pass and renewals, `RC16-Phase41B2-LOCALTEST` | Owner: works on Windows | OWNER-ACCEPTED ON WINDOWS (overall) |
| Print Shows (41A) | Used on Windows during development; covered by the 42A1 "everything works" | Observed on Windows; checklist not itemized |
| Morning Message (39) | Owner-reported Teams formatting result on the Windows VM (2026-12-10, Phase 39 record) | Owner-reported |

No per-item checklist results, Narrator, display-scaling measurements or printing figures were reported and none are
claimed. Records: `docs/rc16-development-closeout.md` §2 and the phase records.

Accepted vs. released: `92680d6` (42A1) → `50b908d` adds the Phase 42A record (docs), the Phase 41B source (accepted
separately in 41B2, which was built from the same working-tree content), test-only and documentation commits, the
version, the bundled What's New and the packaged guides. **The exact integrated combination in the RC.16 ZIP (42A +
41B together) has not itself been run on Windows**; each part was accepted in its own LOCALTEST build. The release ZIP
has not been run on Windows.

## 4. Source branch and commits

| | |
|---|---|
| Starting HEAD | `1433a55`; only `docs/phase38a-github-repository-file-audit.md` untracked; local `origin/*` refs last fetched 2026-11-28 (remote not contacted) |
| RC.15 tag | `v0.1.0-rc.15` → `19cbf8b`, ancestor of HEAD |
| `c5fb188` | Version `0.1.0-rc.16` / `0.1.0.16`; bundled What's New; 9 version-ordering test cases — **in the ZIP** |
| `50b908d` | Tester guide and portable README for RC.16 — **release source commit**, in the ZIP |
| this commit | This record, the GitHub notes draft, spec/architecture status lines, index — documentation only, **not in the ZIP** |

## 5. Version changes

| Location | Value |
|---|---|
| `Directory.Build.props` `<Version>` / `<FileVersion>` | `0.1.0-rc.16` / `0.1.0.16` (AssemblyVersion stays `0.1.0.0`) |
| First-party DLLs, EXEs, `deps.json` (from the ZIP) | `0.1.0-rc.16+50b908dff58813983ec709116c2f24ec64b2bdda` |
| About this build | should read `0.1.0-rc.16 (50b908d)` — confirmed on Windows only after install (§13) |
| Bundled What's New | `Version: 0.1.0-rc.16`, title "Admissions Placement, Morning Message and Print Shows", date 2026-12-11 (`BundledReleaseNotes_MatchTheBuiltVersion` passes; text present once in `Carowinds.Passdown.Desktop.dll`) |
| Asset names | `Carowinds-Operations-0.1.0-rc.16-win-x64.zip`, `.update.json`, `.update.json.sig` |
| Tag (when authorized) | `v0.1.0-rc.16` |
| Not changed | `appsettings.json` (byte-identical to RC.15's), updater, signing tool, migrations, sync, manifest format 1 |

**Version ordering.** `0.1.0-rc.16-LOCALTEST.*` identities (including the owner's accepted `phase42a1`) sort **above**
`0.1.0-rc.16` and are never offered it; new tests pin this. A Windows computer currently running a LOCALTEST build must
extract the RC.16 ZIP instead. The updater test must start from a genuine RC.15.

## 6. Release notes draft

- Bundled What's New: `src/Carowinds.Passdown.Desktop/ReleaseNotes/release-notes.md`.
- GitHub prerelease body draft: [`rc16-release-notes.md`](rc16-release-notes.md) (not posted).
- Manifest notes draft (the `--notes` file for `create-manifest`, used verbatim in the §11 dry run):

> **Before you install** — RC.16 does not change the database (RC.11–RC.15: nothing upgraded; RC.10 or older: the RC.11
> update runs first with its own backup). The updater makes and checks a database backup before changing any file. With
> Personal Sync on several computers, update one first, check it, then the others.
>
> **What's new** — Admissions Placement: a new Placement section (Day, Week and Overview) with location operating rules,
> an Admissions Roster in Settings (Admissions One accepts only active Supervisor & Above), Copy Picture for Teams and
> import from the Admissions workbook. A Morning Message for team leads (Associate Passdown › Actions) with Copy
> Formatted for Teams. Print Shows prints or saves a guest-friendly show schedule for the date. Silver, Gold and
> Prestige Season Passes are read correctly again after the official page changed, and Gold and Prestige renewal prices
> are checked on the official Six Flags checkout. Include in Passdown now says how many shows and Season Pass prices
> will print, and the Dashboard shows the Daily Feature's math formatted. Placement, the roster and Morning Message text
> stay on this computer: they are not synchronized and are not added to drafts or finalized History.

Claims checked against spec §4.3, §6.1, §12.1, §24, §24A and the phase records: no claim of synchronization for the new
local data; the retired Builder is not described as restored; Copy Formatted / Copy Picture described as for Teams only;
renewal prices described as checked on the official checkout with last-verified fallback; no deferred Phase 42 item
listed; no Windows test claimed beyond the owner's overall acceptance.

## 7. File changes (this milestone)

`Directory.Build.props`; `src/Carowinds.Passdown.Desktop/ReleaseNotes/release-notes.md`;
`tests/Carowinds.Passdown.Domain.Tests/Updates/SemanticVersionTests.cs` (+2 cases);
`tests/Carowinds.Passdown.Domain.Tests/Updates/UpdateChannelPolicyTests.cs` (+7 cases);
`packaging/windows/TESTER-GUIDE.txt`; `packaging/windows/README-portable-release.md`; `AGENT_BUILD_SPEC.md` (status
sentences); `docs/architecture.md` (release state); `docs/architecture/updates-and-release.md` (record link);
`docs/README.md` (index); `docs/rc16-development-closeout.md` (pointer); this record; `docs/releases/rc16-release-notes.md`.

## 8. Compatibility review (`19cbf8b..50b908d`)

| Contract | Verified value | Result |
|---|---|---|
| SQLite schema | 18; no file under `Infrastructure/Storage` changed since RC.15 | PASS — no migration |
| Personal Sync | envelope 1; `Infrastructure/PersonalSync` unchanged; no new sync channel | PASS |
| Draft payload / finalized snapshot | 4 / 2 (guarded by `DocumentedSchemaVersionTests`) | PASS |
| Local data | unchanged location `%LOCALAPPDATA%\Carowinds Passdown`; new local-only files created on demand: `admissions-placement.json`, `admissions-placement-rules.json`, `admissions-roster.json`, `placement-display.json`, `morning-message-v2.json` (format 1, newer-version refusal); retired Builder files never read, written or deleted | PASS |
| Weather, pricing history, overrides | `Weather` code unchanged; 41B keeps identities and last-known-good | PASS |
| Official retrieval | one added anonymous request type on the existing official accesso host (owner-approved, spec §6.1) | PASS (approved change) |
| Printing / PDF output | `Infrastructure/PdfOutput` unchanged; Print Shows uses the existing path; Passdown PDF unchanged | PASS |
| Updater, signing tool, trusted key, `appsettings.json` | no diff since RC.15; `appsettings.json` byte-identical | PASS |
| Dependencies | no `.csproj`, package or packaging-script/rules change since RC.15 (only `Directory.Build.props` version); ZIP file list identical to RC.15's 307 files | PASS |

A real RC.15 profile upgraded by the RC.16 updater has **not** been tested (§13).

## 9. Automated validation

Run in a fresh clone of `50b908d` (no `bin`/`obj`, no local Claude files), macOS, Release, `Category!=LiveSmoke`,
memory watchdog 3 GB.

| Check | Result |
|---|---|
| Clean Release build (solution, includes `tools/update-signing`) | **0 warnings, 0 errors** |
| Domain / Application / Infrastructure / Documents | 513 (+9) / 1,608 / 1,558 / 715 |
| Ui.Tests mixed partition | 2,348 |
| Run-alone classes | `OperationsCalendarViewTests` 35, `Phase15ERealWindowLayoutTests` 171, `RealWindowStartupTimingTests` 2, `SpellCheckNavigationLifecycleTests` 7, `Phase21DMathEditorWindowTests` 4, `Phase33PreviewWindowTests` 63 |
| **Total** | **7,024 passed, 0 failed, 0 skipped** (baseline 7,015 + 9 version-ordering cases; nothing removed, skipped or weakened) |
| Repository guards | **31 / 31** |
| `RealReleaseZip_WhenSupplied_PassesEveryRule` (`CAROWINDS_RELEASE_ZIP` = the staged ZIP) | **PASS** |
| Live tests | NOT EXECUTED (opt-in) |

## 10. Windows package details

| | |
|---|---|
| Kind | **Release-preparation (staging) package** — production mode, unsigned, no manifest, not published; not a LOCALTEST build |
| File | `artifacts/release-candidates/0.1.0-rc.16/Carowinds-Operations-0.1.0-rc.16-win-x64.zip` (git-ignored, read-only) |
| Source | `50b908d`, pristine `git clone` + detached checkout (0 changed files); frozen-release guard active, no `-LocalTestLabel` |
| Command | `pwsh -NoProfile -File packaging/windows/Build-PortableRelease.ps1` (PowerShell 7.6.10) |
| Version | `0.1.0-rc.16+50b908d…`; FileVersion `0.1.0.16`; `win-x64`, self-contained, ReadyToRun, not single-file |
| Files / bytes | 307 / **77,426,494** (ZIP); 172,782,836 uncompressed; one top-level folder `Carowinds-Operations-0.1.0-rc.16-win-x64` |
| SHA-256 | **`e866bec8d4654e9e9a353eb9cbd45c7dc7d00263bdceccf62a3c55381b0020eb`** |
| Script validation | passed on the staging folder and on the ZIP (307 files); build log has no warnings or errors |
| `unzip -t` | no errors |

The candidate stays outside `artifacts/releases` (placing it there freezes the version); publication copies the same
bytes there.

| Content check (all 307 files of a fresh extraction) | Result |
|---|---|
| File list identical to RC.15's 307 files | PASS |
| Files differing from RC.15: six first-party DLLs, both EXEs, both `deps.json`, `README.txt`, `TESTER-GUIDE.txt` (12); every third-party, native, license and `.cmd`/`.ps1` file byte-identical | PASS — no new dependency or native binary |
| No database, WAL/SHM, PDB, key/PEM/PFX, log, PDF, manifest/signature, weather/placement/roster/Morning Message file, fixture, test tool, `.DS_Store` or Claude file by name | PASS |
| No `LOCALTEST`, `LOCAL-ONLY`, `phase42a1` or developer path text in any file | PASS |
| `rc.15` text in first-party files: historical database lines of `README.txt`/`TESTER-GUIDE.txt` and "rc.11 through rc.15" in the bundled What's New | PASS |
| Private-key scan (16-byte windows of the signing key's DER and PEM body, contents never printed) | **0 hits in 307 files** |
| `TESTER-GUIDE.txt` and `README.txt` byte-identical to `packaging/windows/` at `50b908d` | PASS |
| `Carowinds.Passdown.Desktop.exe` / `Updater.exe` PE32+ GUI x86-64 | PASS |
| Earlier artifacts: all 13,805 files under `artifacts/` hashed before and after (excluding the new candidate folder) | byte-identical — PASS (RC.15 candidate and every LOCALTEST untouched) |

## 11. Signing readiness

| Item | Established procedure (unchanged since RC.8) |
|---|---|
| Tool | `tools/update-signing` (unchanged since RC.15) |
| Commands | `create-manifest --zip … --version 0.1.0-rc.16 --channel release-candidate --title "Admissions Placement, Morning Message and Print Shows" --notes <notes.md>`; `sign --manifest … --key-id carowinds-release-1 --private-key <key>`; `verify --manifest … --signature … --appsettings …` |
| Private key | `~/.carowinds-signing/carowinds-release-1.pem`, outside the repository; present, mode `0600`, 240 bytes (`stat` only; used solely, in memory, for the §10 package scan — never printed, copied or used for signing) |
| Trusted public key | `carowinds-release-1` in `appsettings.json`, identical to RC.15's, so RC.15 (and RC.14/RC.13) trust the same key |

**Isolated dry run** (session scratch folder, copy of the staged ZIP, throwaway key): manifest format 1,
`carowinds-operations`, `0.1.0-rc.16`, `release-candidate`, `win-x64`, the §5 title, the §6 notes; signed with key ID
`dryrun-throwaway`. `verify` with a trust list holding only the throwaway key → **VERIFIED** (307 files, package
`e866bec8…0020eb`); against the real `appsettings.json` and RC.15's → **NOT VERIFIED: UnknownKey**; version altered →
**InvalidSignature**; package SHA-256 altered → **InvalidSignature**; package name, size and SHA-256 equal the ZIP; 307
manifest entries recomputed from the ZIP, **0 mismatches**. Throwaway private key deleted. **Production signing NOT
EXECUTED (not authorized).**

## 12. Manifest readiness

| Field | Prepared value |
|---|---|
| `formatVersion` / `productId` / `version` / `channel` / `runtimeIdentifier` | 1 / `carowinds-operations` / `0.1.0-rc.16` / `release-candidate` / `win-x64` |
| `title` | "Admissions Placement, Morning Message and Print Shows" |
| `releaseNotes` | §6 manifest notes |
| `package` | `Carowinds-Operations-0.1.0-rc.16-win-x64.zip`, 77,426,494 bytes, `e866bec8…0020eb`, root `Carowinds-Operations-0.1.0-rc.16-win-x64` |
| `files` | 307 entries |
| Download URL (derived, not stored) | `https://github.com/KASHO7/Passdown/releases/download/v0.1.0-rc.16/Carowinds-Operations-0.1.0-rc.16-win-x64.zip` — **does not exist yet** |

## 13. RC.15 → RC.16 updater acceptance plan (after publication; nothing run)

The app discovers releases only through the public GitHub releases API, so a genuine in-app test needs the published
assets. Use a disposable Windows account or VM snapshot — never the real installation or a real sync folder.

Starting state: download the **published RC.15** ZIP (tag `v0.1.0-rc.15`), verify SHA-256
`64b5d17b7921a48dbdf8c3eec9ebbbcb61a3cb509bfe9720079cbed4973981dc`, extract to a new folder; About shows
`0.1.0-rc.15 (19cbf8b)`. Do **not** start from a LOCALTEST build. Create made-up data: a future-date draft (attendance,
note, Daily Feature), an Operational Note, a display-price override, Appearance Dark, PDF style Modern; Personal Sync
with a new empty test folder and Sync Now. Close and reopen; back up `%LOCALAPPDATA%\Carowinds Passdown`.

| # | Step | Expected |
|---|---|---|
| 1–2 | Check for Updates | `0.1.0-rc.16` "Admissions Placement, Morning Message and Print Shows" offered as newer; no downgrade |
| 3–4 | Notes, signature | §6 manifest notes; no signature warning |
| 5–6 | Release, package | tag `v0.1.0-rc.16`; SHA-256 `e866bec8…0020eb` |
| 7–11 | Install Update → Restart and Install | download and verification pass; RC.16 relaunches from the same folder; What's New shows RC.16 notes |
| 12 | About | `0.1.0-rc.16 (50b908d)` |
| 13–17 | Data | draft, History, Price History, override, Appearance, PDF style, Personal Sync settings unchanged; new `pre-update-0.1.0-rc.15-to-0.1.0-rc.16…` backup |
| 18 | New features | Placement section opens on today in Day view; Settings › Admissions Roster present; Passdown › Actions › Morning Message… opens; Shows › Print Shows opens; Check Online shows Silver, Gold and Prestige |
| 19 | PDF | Create PDF, Save PDF, Print in Classic, Compact, Modern |
| 20 | No unexpected change | no database-upgrade message (schema 18); Sync Now succeeds; no Placement/Morning Message file in the sync folder |

Negative tests (tampered package, invalid signature, interrupted download, failed install, manual rollback to RC.15
against the same data folder): automated and dry-run coverage PASS on the build host; Windows NOT EXECUTED.

## 14. Known limitations

- The RC.15 → RC.16 in-app update has not been run (needs publication); the release ZIP has not been run on Windows.
- Windows acceptance is overall only (§3); the integrated 42A + 41B combination was not run as one LOCALTEST build.
- Placement, roster and Morning Message text are per computer; nothing synchronizes them.
- Copy Picture and Copy Formatted target Microsoft Teams; other paste targets are not validated.
- Renewal prices depend on the official checkout API answering; on failure the last verified value is kept and flagged.
- Printing is still a high-resolution raster per page. All performance figures are Mac measurements.

## 15. Risks

| Risk | Mitigation |
|---|---|
| The owner's Windows PC runs a LOCALTEST build and is never offered RC.16 | Tester guide and notes: extract the ZIP; the updater test starts from published RC.15 |
| Users expect placements on a second computer | Notes, guide and README say they stay on this computer |
| Official page or checkout changes again | Last-known-good kept; partial-verification wording; two-check retirement rule |
| Owner wants wording changes after reviewing the notes | Bundled notes are in the ZIP: change them, rebuild from a new commit as `0.1.0-rc.16` (nothing published or frozen) and repeat §9–§11 |

## 16. Deferred features

Manager workflow; Phase 42 audit items UX-04 and UX-06 onward; Placement/roster synchronization; Placement on the
Passdown PDF; Morning Message synchronization (retired); seasonal themes; Personal Tasks/Issue Tracking.

## 17. Release blockers

None found. Before calling RC.16 released (not blockers of preparation): owner review of the notes, publication
authorization (§18), production signing, publication, post-publication verification and the RC.15 → RC.16 Windows update.

## 18. Publication authorization boundary

**Prepared (local):** version `0.1.0-rc.16`, bundled What's New, packaged guides, GitHub notes draft, manifest notes,
staged unsigned ZIP with its hash, signing procedure validated by a dry run, updater plan, this record.

**Not authorized (not done):** fetch-and-push, merge to `main`, tag `v0.1.0-rc.16`, GitHub release, asset upload,
production signing, any public manifest change, key rotation. RC.15 and earlier tags, releases and assets untouched.

## 19. Next steps (only after separate owner authorization)

1. `git fetch`; confirm `origin/main` is still `ab603e6` (otherwise inspect first) and no `v0.1.0-rc.16` tag or release
   exists. Push `feature/admissions-placement`; merge to `main` through a pull request with a merge commit
   (`docs/rc16-development-closeout.md` §13.5 — simulated conflict-free; removes only the 17 Claude files from `main`).
   Back up local Claude files first (`~/Documents/Passdown-claude-backup-2026-12-11`).
2. Re-hash the staged ZIP (`e866bec8…0020eb`, 77,426,494 bytes); re-run `RealReleaseZip`; copy it unchanged to
   `artifacts/releases/` (read-only); re-hash earlier artifacts.
3. Write the §6 notes to a scratch `notes.md`; `create-manifest` (§11 command, `artifacts/releases/…zip`); `sign` with
   `carowinds-release-1`; `verify` against the current and RC.15 `appsettings.json` → VERIFIED; tamper checks; per-file
   recomputation; make the three files read-only; record sizes and hashes.
4. Fill the hash and test-count lines of `rc16-release-notes.md`; commit the record update.
5. Tag `v0.1.0-rc.16` → **`50b908d`** (annotated); push only that tag.
6. Create the GitHub **prerelease** "Carowinds Operations v0.1.0-rc.16" (not latest) with the three files and the notes.
7. Download the assets anonymously, compare hashes, verify against RC.15's trusted keys, run `RealReleaseZip`, and a
   read-only discovery check (installed `0.1.0-rc.15` → `UpdateAvailable 0.1.0-rc.16`; `0.1.0-rc.16-LOCALTEST.phase42a1`
   → `UpToDate`).
8. Owner runs §13 on Windows; record the result as a later sign-off.

Published assets and the tag must never be replaced; any change after publication ships as `0.1.0-rc.17`.

## 20. Architecture and specification review

- **Product specification: updated (status only).** §4.4 and the §12.1 / §24.1 / §24A.1 status lines record overall
  Windows acceptance and the prepared, unpublished RC.16 candidate (authority: the owner's request to start RC.16
  release preparation, 2026-12-11, and the acceptance reports in the close-out record). No requirement changed; "not yet
  released" stays true until publication.
- **Architecture documentation: updated (status only)** — `docs/architecture.md` release state and
  `docs/architecture/updates-and-release.md`; all other areas reviewed — no change required.

## 21. Publication (2026-12-11 local / 2026-12-12 UTC)

Authorization: the product owner replied "Yes, publish RC.16" (2026-12-11) to the question naming push, merge to `main`
through a pull request, tag `v0.1.0-rc.16` on `50b908d`, production signing and the GitHub prerelease.

| Step | Evidence | Result |
|---|---|---|
| Remote state before | `git fetch`: `origin/main` = `ab603e6` (unchanged since 2026-11-28); no `v0.1.0-rc.16` tag or release; RC.10–RC.15 tags unchanged; no open PR | PASS |
| Pre-push check | no key, database, ZIP, signature or secrets file in `origin/main..92a8c6c`; simulated merge clean | PASS |
| Branch | `feature/admissions-placement` pushed (new remote branch) at `92a8c6c` | PASS |
| Merge | [PR #10](https://github.com/KASHO7/Passdown/pull/10) merged with a merge commit: `origin/main` = **`d25d386`** (parents `ab603e6`, `92a8c6c`); tree identical to `92a8c6c`; removes the 17 Claude files from `main` as planned. No CI workflows exist. Local `main` ref not moved and not checked out (checking out would delete local ignored Claude files) | PASS |
| Freeze | staged ZIP re-hashed (`e866bec8…0020eb`), copied unchanged to `artifacts/releases/` | PASS |
| Manifest | `create-manifest` (§11 command, §6 notes): format 1, `0.1.0-rc.16`, `release-candidate`, `win-x64`, title "Admissions Placement, Morning Message and Print Shows", `publishedAtUtc` 2026-12-12T03:37:13Z (signing time); 307 entries recomputed from the ZIP, 0 mismatches; package name, size and SHA-256 match | PASS |
| Production signing | `sign --key-id carowinds-release-1 --private-key ~/.carowinds-signing/carowinds-release-1.pem` (key never printed or copied) | PASS |
| Verify | VERIFIED against current and RC.15 `appsettings.json`; altered version → InvalidSignature | PASS |
| Artifacts | read-only, earlier 13,805 files under `artifacts/` byte-identical before and after | PASS |
| Tag | annotated `v0.1.0-rc.16` (object `561079b`) → **`50b908dff58813983ec709116c2f24ec64b2bdda`**, confirmed with `git ls-remote`; only this tag pushed | PASS |
| Release | created as a draft with the three assets (GitHub digests = local SHA-256), body = `rc16-release-notes.md` below its header, then published: https://github.com/KASHO7/Passdown/releases/tag/v0.1.0-rc.16 — "Carowinds Operations v0.1.0-rc.16", **prerelease**, not latest (`/releases/latest` 404, as before), published 2026-12-12T03:38:54Z; page HTTP 200 anonymously | PASS |
| Anonymous downloads | all three assets HTTP 200 and byte-identical to `artifacts/releases`; downloaded manifest VERIFIED with RC.15 trusted keys; `RealReleaseZip` on the downloaded ZIP PASS | PASS |
| Live discovery (read-only scratch console with `GitHubReleaseSource`, `EcdsaUpdateManifestVerifier`, `UpdateDiscoveryService` and RC.15 `appsettings.json`) | installed `0.1.0-rc.15` → **UpdateAvailable `0.1.0-rc.16`**, title "Admissions Placement, Morning Message and Print Shows", package `e866bec8…0020eb`, 0 rejected; `0.1.0-rc.14` → same offer; `0.1.0-rc.16` → UpToDate; `0.1.0-rc.16-LOCALTEST.phase42a1` → UpToDate (as designed). Nothing installed | PASS |
| RC.15 release | prerelease, published 2026-11-28T15:01:47Z, three assets with unchanged sizes and digests | PASS |
| **RC.15 → RC.16 in-app update on Windows (§13)** | awaiting the owner's run from a genuine published RC.15 installation in a disposable account (never a LOCALTEST install) | **NOT EXECUTED** |

Deviation from §19: the first draft body was empty because a text-extraction command failed; it was corrected on the
draft before publishing, so no public state had empty notes. Published assets and the tag are now immutable: any change
ships as `0.1.0-rc.17`.

## 22. Later sign-off: RC.15 → RC.16 Windows in-app update (owner-confirmed, 2026-12-11)

Added after publication as a separate sign-off; §1–§21 are unchanged except the status line at the top. Published
assets and the tag were not touched.

Evidence: the product owner ran the genuine published RC.15 → RC.16 Windows in-app update and reported "all the test
pass", with all ten items of the owner-facing updater acceptance checklist marked complete (owner brief "RC.16 — Final
Windows Acceptance and Release Closure", 2026-12-11). Claude did not run, observe or independently reproduce the
update; the results below are the owner's.

| # | Check (owner-facing checklist) | Result |
|---|---|---|
| 1 | Starting point was a genuine published RC.15 installation, not a LOCALTEST build | **OWNER-CONFIRMED ON WINDOWS** |
| 2 | Existing drafts, History and settings verified before updating | **OWNER-CONFIRMED ON WINDOWS** |
| 3 | RC.16 update discovered inside the application | **OWNER-CONFIRMED ON WINDOWS** |
| 4 | Correct release notes displayed | **OWNER-CONFIRMED ON WINDOWS** |
| 5 | Update downloaded and installed through the built-in updater | **OWNER-CONFIRMED ON WINDOWS** |
| 6 | Application restarted successfully | **OWNER-CONFIRMED ON WINDOWS** |
| 7 | About displayed `0.1.0-rc.16` | **OWNER-CONFIRMED ON WINDOWS** |
| 8 | Existing data and preferences preserved | **OWNER-CONFIRMED ON WINDOWS** |
| 9 | New RC.16 features accessible | **OWNER-CONFIRMED ON WINDOWS** |
| 10 | A subsequent update check reported the application up to date | **OWNER-CONFIRMED ON WINDOWS** |

Scope of this sign-off: the ten checks above, as the owner reported them. It does **not** separately verify, and no
result is claimed for: Narrator or other screen-reader behaviour, display-scaling measurements, performance
benchmarks, printing figures, the detailed §13 sub-steps beyond the ten checks (for example the backup folder name,
PDF styles one by one, Sync Now against a test folder), the §13 Windows negative tests (tampered package, invalid
signature, interrupted download, failed install, manual rollback), RC.14/RC.13/RC.12/RC.11 → RC.16 in-app updates, or
the itemized historical phase checklists (Phases 39–42A), whose acceptance remains overall only (§3).

## 23. Final release status and closure (2026-12-11)

| Item | Status |
|---|---|
| Published | **YES** — GitHub prerelease "Carowinds Operations v0.1.0-rc.16", published 2026-12-12T03:38:54Z, not a draft, not marked latest |
| Production signature verified | **YES** — manifest signed with `carowinds-release-1`; VERIFIED locally and after anonymous download against the RC.15 and RC.16 trusted keys (§21) |
| Public release assets verified | **YES** — re-checked at closure: the three GitHub asset digests equal the local `artifacts/releases` SHA-256 values below |
| Genuine Windows updater acceptance | **PASSED** — owner-confirmed RC.15 → RC.16 (§22) |
| Release cycle | **COMPLETE** — RC.16 is frozen; all future application changes target `0.1.0-rc.17` or later |

Release identity (verified at closure by `git rev-parse`, `git ls-remote` and `gh release view`, without switching
branches):

| | |
|---|---|
| Version | `0.1.0-rc.16` (FileVersion `0.1.0.16`) |
| Release tag | `v0.1.0-rc.16` (annotated object `561079b`) → `50b908dff58813983ec709116c2f24ec64b2bdda`, locally and on `origin` |
| Release source | `50b908d` |
| Remote `main` (last fetched at closure) | `fb7a764` (merge of [PR #11](https://github.com/KASHO7/Passdown/pull/11), after [PR #10](https://github.com/KASHO7/Passdown/pull/10) → `d25d386`) |
| Signing identity | `carowinds-release-1` |
| ZIP | `Carowinds-Operations-0.1.0-rc.16-win-x64.zip`, 77,426,494 bytes, SHA-256 `e866bec8d4654e9e9a353eb9cbd45c7dc7d00263bdceccf62a3c55381b0020eb` |
| Manifest | `…update.json`, 52,465 bytes, SHA-256 `07e102738ab414726689746b6925512f5f68a8ea45ab92b61f149c240f367adb` |
| Signature | `…update.json.sig`, 201 bytes, SHA-256 `34c03af917687bfbd1d47717af590ee29f390cadc3af23f7344a536760503752` |

Unchanged at closure: tags `v0.1.0-rc.14` → `3d603f0` and `v0.1.0-rc.15` → `19cbf8b`; the RC.15 release and its three
assets (sizes and digests as published); the RC.16 assets and tag.

Freeze: no further RC.16 package, manifest or signature will be built; release assets and the tag will not be replaced
or moved. Remaining limitations are those of §14 and the unverified items listed in §22.

