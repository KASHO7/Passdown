# RC.18 release preparation — 0.1.0-rc.18

Date: 2026-12-30 · Local branch `release/0.1.0-rc.18` · **Release source commit `0b636a1`**
(`0b636a148c8ea88f1de68bd77bdf54b92a887fe3`). Built locally on the macOS build host. **The package comes from this commit.** The commit that adds this record
comes after it, changes documents only and is not in the package, so the package is not rebuilt for it.

**Publication: NOT AUTHORIZED.** The owner approved step A (version, What's New, packaged guides, two test files), step B (unsigned package) and step C
(the finished ZIP and this record) on 2026-12-30. Nothing is pushed, signed, tagged or published.

Product specification: Updated (Windows status of §24A.15 only; the requirements were updated with each change). Architecture documentation: Reviewed — no
changes required (updated with each pull request; release status follows at closure).

Result values: **PASS** (build-host check) · **OWNER, OVERALL** (owner statement about Windows without results per step) · **NOT RUN**.
Claude ran no Windows test.

## 1. Scope (`v0.1.0-rc.17..0b636a1`)

| Area | Source | In the app? |
|---|---|---|
| Operational note text loss | PR #26 | Yes |
| Personal Sync conflicts, sync folder identity | PRs #28, #33 | Yes |
| Finalized History: other computers' versions, review, folder check, Send Again, recovery after a lost database | PRs #30–#32, #34, #35 | Yes |
| Backup and restore helpers for the operational data | PR #36 | Package, not in the app |
| Park hours | PRs #37, #40 | Yes |
| Unsaved text when updating or closing, Not Now | PRs #38, #40 | Yes |
| Placement safe saving, Placement Sync, Placement Insights, Morning Message typography | PR #39 | Yes |
| Print buffer | PR #41 (supersedes the implementation of draft PR #16) | Yes |
| Version, What's New, packaged guides | `0b636a1` | Yes |
| Storage and project backup tools, records | PRs #25, #27, #29, #42 | No |

Not in RC.18: PR #16 itself, settling unmatched names (Phase 44C), the Calendar marks for early closings and the other UI/UX WINS.

## 2. Compatibility with RC.17

| Contract | Result |
|---|---|
| SQLite schema | **18 → 19**, one new table, after a checked copy. RC.17 and older can't open the database afterwards |
| Personal Sync envelope 1, draft payload 4, finalized snapshot 2 | unchanged; the optional `Includes` field is new and readable by older versions |
| Placement and roster files, version 1 | unchanged; Placement Sync adds its own shared files, off by default |
| `appsettings.json`, channel, trusted key, updater project, dependencies, outside connections | unchanged |
| Packaging and content rules | the backup helpers added |
| Computers that share a folder | must all be updated together (in the notes and guides) |
| Going back | only by restoring a backup from before the update; later changes are then missing |

The update from RC.17 is started and closed by RC.17, so RC.18's protection of unsaved text doesn't cover it. RC.17 doesn't contain the backup helpers: they are
started from a separately extracted RC.18 folder (in the notes and guides). `0.1.0-rc.18-LOCALTEST.validation` sorts above RC.18 and is never offered it (pinned by tests).

## 3. Automated validation (clone of `0b636a1`, macOS, Release)

Clean build 0 warnings. Domain 533, Application 1,762, Infrastructure 2,575, Documents 730, UI mixed 2,929, run-alone classes 35 + 230 + 2 + 7 + 4 + 67:
**8,874 passed, 0 failed, 0 skipped.** Live website tests: NOT RUN (opt-in).

## 4. Package

| | |
|---|---|
| File | `Carowinds-Operations-0.1.0-rc.18-win-x64.zip`, unsigned, local, read-only |
| Size, files | 79,421,103 bytes; 310 files; 177,663,745 bytes unpacked; one top folder |
| SHA-256 | **`9bf008eefe68e718b4ac21b0fd0bb7bf7dbad4d637b3fcebaede2bcea972e483`** |
| Source | clean clone of `0b636a1` without earlier build output; `Build-PortableRelease.ps1` without a label |

| Check | Result |
|---|---|
| Content validation of folder and ZIP; real-ZIP test; archive test | PASS |
| Version `0.1.0-rc.18+0b636a1…` and file version `0.1.0.18` in all six app libraries and both programs; 64-bit Windows | PASS |
| Against RC.17: three files added (the two backup helpers and their script), none removed, 12 changed, all of the app or its guides; third-party files identical | PASS |
| Against the validated test build: only the test label removed; the 8 app programs and libraries, two `deps.json` and two guides differ | PASS, explained by version and texts |
| Guides, notices and helpers equal the source; What's New present once; settings equal the source and RC.17 | PASS |
| No database, key, log, PDF, manifest or Placement, roster, message or weather data file; no key text, token or private path of this computer | PASS |
| `LOCALTEST` only in one sentence of the tester guide that explains test builds | PASS |
| Comparison with the production signing key | **Not performed — intentionally skipped to avoid accessing the production signing key** (owner, 2026-12-30) |
| Earlier artifacts: 9,803 files read again | unchanged, except the local inventory list, which got new lines |

## 5. Signing rehearsal (throwaway key, deleted afterwards)

VERIFIED with the throwaway key; UnknownKey against the trust lists of RC.18 and RC.17; InvalidSignature after changing the version and after changing the package
hash. Package name, size and hash and all 310 entries recomputed from the ZIP: 0 mismatches. Production signing: **NOT RUN, not authorized.**

Manifest values: format 1, `0.1.0-rc.18`, `release-candidate`, `win-x64`, title "Placement and Reliability Update", notes = the text of the bundled What's New.

## 6. Windows evidence

| Item | Result |
|---|---|
| Combined check, 15 scenarios, unsigned test build of `e06197c` ([plan and result](../windows-validation-rc18.md)) | OWNER, OVERALL ("It works", 2026-12-30); all performed, single results not reported |
| Application code since that build | unchanged; only version, What's New, guides, tests and documents |
| RC.18 ZIP itself, SHA-256 `9bf008ee…e483` | **PENDING**: a short check by the owner, required before signing (start, version in About, saved made-up data after a restart, a PDF) |
| RC.17 → RC.18 in-app update | NOT RUN: untested until publication, because it needs the published files |
| Backup and test restore on each operational computer | OPEN, required before RC.18 is installed there |

## 7. Known limits

- A new note that was never saved, a price in the small price window and a time still being typed are not kept when they are closed. An update can't be started past them.
- An early closing appears only once the official source publishes it.
- Pressing Not Now while an updater is already waiting is covered by automated tests only.
- The limits in the linked records of each area stay as they are.

## 8. Blockers and next steps

No blocker found. Before F the owner's short Windows check of the exact ZIP (§6). Each step needs its own approval: D push and pull request · E merge · F freeze and sign · G tag · H draft on GitHub ·
I publish · J closure with the owner's RC.17 → RC.18 update result.
