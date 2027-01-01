# RC.19 release preparation — 0.1.0-rc.19

Date: 2026-12-31 · Local branch `release/0.1.0-rc.19` · **Release source commit `179d1e2`** (`179d1e25352d9c392bc6e7618c580d42d1961f8a`). Built on the macOS
build host. The commit that adds this record changes documents only and is not in the package.

**Published 2027-01-01T07:17:53Z as a GitHub prerelease** (§9); RC.18 → RC.19 update on Windows passed (owner, §10); **release cycle complete, RC.19 is
frozen** (§11). §1–§8 record the preparation as it stood before publication.

**Publication: NOT AUTHORIZED** (at that time). The owner approved step A (version, What's New, packaged guides, tests; the 12 closing dates may be public) and step B
(unsigned package, no key scan) on 2026-12-31. Nothing is pushed, signed, tagged or published.

Product specification: Reviewed — no changes required (updated with each stage). Architecture documentation: Reviewed — no changes required (same).

Result values: **PASS** (build-host check) · **OWNER, OVERALL** (owner statement without results per check) · **NOT RUN**. Claude ran no Windows test.

## 1. Scope (`v0.1.0-rc.18..179d1e2`)

RC.19 UI/UX WINS, Stages 1 to 9 with the follow-ups of 2026-12-31 ([overview](../rc19-stage9-final.md)); version, What's New and guides `179d1e2`; the RC.18
closure records (documents). Not included: PR #16, settling unmatched names (Phase 44C), perks of 2026 before November other than September's weekend.

## 2. Compatibility with RC.18

| Contract | Result |
|---|---|
| SQLite schema 19, Personal Sync envelope 1, draft payload 4, finalized snapshot 2, Placement and roster files 1 | unchanged |
| Records of hours, perks and deals | additive, in existing tables; local to each computer |
| Settings, channel, trusted key, updater project, dependencies, packaging scripts | unchanged |
| Computers that share a folder | update together (in the notes) |
| Going back to RC.18 | not recommended: it can drop new details of perks and deals, and those not seen for 400 days (in the notes) |

`0.1.0-rc.19-LOCALTEST.stage9d` sorts above RC.19 and is never offered it (pinned by tests).

## 3. Automated validation (clean clone of `179d1e2`, macOS, Release)

Clean build 0 warnings. Domain 541, Application 1,815, Infrastructure 2,618, Documents 740, UI mixed 3,028, run-alone classes 38 + 239 + 2 + 7 + 4 + 67:
**9,099 passed, 0 failed, 0 skipped.** Repository guards passed. Live website tests: NOT RUN (opt-in).

## 4. Package

| | |
|---|---|
| File | `Carowinds-Operations-0.1.0-rc.19-win-x64.zip`, unsigned, local, read-only |
| Size, files | 79,818,644 bytes; 310 files; 178,648,710 bytes unpacked; one top folder |
| SHA-256 | **`89e35bd6d98c9453ada3f68507ef7cf196a2c2ec0fad43ae00e682c0cc5ea4fc`** |
| Source | pristine clone of `179d1e2` without build output; `Build-PortableRelease.ps1` without a label |

| Check | Result |
|---|---|
| Content validation, real-ZIP test (94), archive test | PASS |
| Version `0.1.0-rc.19+179d1e2…` and file version `0.1.0.19` in all six app libraries and both programs; 64-bit Windows | PASS |
| Against RC.18: no file added or removed, 12 changed, all of the app or its guides; third-party files identical | PASS |
| Against the validated test build: only the test label removed; the 8 app programs and libraries, two `deps.json` and two guides differ | PASS, explained by version and texts |
| A second build from the same commit has the same content in every file | PASS |
| Guides, notices and helpers equal the source; What's New and the settings are in the program and equal the source; settings unchanged since RC.18 | PASS |
| No database, key, log, PDF, manifest or data file; no key text, token or private path of this computer | PASS |
| `LOCALTEST` only in one sentence of the tester guide that explains test builds | PASS |
| Comparison with the production signing key | **NOT DONE** (owner's choice, 2026-12-31) |
| Published ZIPs RC.8 to RC.18 against their signed manifests | unchanged |

## 5. Signing rehearsal (throwaway key, deleted afterwards)

VERIFIED with the throwaway key; UnknownKey against the trust lists of RC.19 and RC.18; InvalidSignature after changing the version and after changing the
package hash. Package name, size, hash and all 310 entries recomputed: 0 mismatches. Production signing: **NOT RUN, not authorized.**

## 6. Windows evidence

| Item | Result |
|---|---|
| Stages 1–4, 10 checks, test build of `d57f738` ([plan](../windows-validation-rc19-stages1-4.md)) | OWNER, OVERALL ("All fine", 2026-12-31) |
| Stages 5–9, 10 checks, test build of `0ea1cbe` ([plan](../windows-validation-rc19.md)) | OWNER, OVERALL ("All fine", 2026-12-31); printer, scaling, Narrator and OneDrive not reported one by one |
| Application code since that build | unchanged; only version, What's New, guides, tests and documents |
| RC.19 ZIP itself, SHA-256 `89e35bd6…a4fc` | OWNER, passed: "All 5 passed" (2026-12-31): start, version and What's New, text kept after a restart, PDF, perk month |
| RC.18 → RC.19 in-app update | NOT RUN: needs the published files |

## 7. Known limits

- Records of hours, perks and deals begin with the first online check after the update; each computer has its own.
- Text still being typed is lost when Windows shuts down or the app is forced to end.
- The limits in the linked stage records stay as they are.

## 8. Next steps

Each needs its own approval: D push and pull request · E merge · F freeze and sign · G tag · H draft on GitHub · I publish · J closure with the owner's
RC.18 → RC.19 update result.

## 9. Publication (2026-12-31 to 2027-01-01)

The owner approved each step separately, with its exact values: C to I.

| Step | Evidence | Result |
|---|---|---|
| D push and pull request | `release/0.1.0-rc.19` at `4b54ce6`; [PR #45](https://github.com/KASHO7/Passdown/pull/45). Before it: `main` at `78e1e87`, no RC.19 tag or release | PASS |
| E merge | merge commit `a9a35af`; content identical to `4b54ce6` | PASS |
| F freeze and sign | ZIP copied unchanged and read-only; signed by the owner personally with `carowinds-release-1`; VERIFIED with the trust lists of RC.19 and RC.18; altered version and altered hash → InvalidSignature; 310 entries recomputed, 0 mismatches | PASS |
| G tag | annotated `v0.1.0-rc.19` (object `48daa76`) → `179d1e2`; only this tag pushed | PASS |
| H draft | three files, downloaded again and identical; text equal to `rc19-release-notes.md` below its header | PASS |
| I publish | 2027-01-01T07:17:53Z, [Carowinds Operations v0.1.0-rc.19](https://github.com/KASHO7/Passdown/releases/tag/v0.1.0-rc.19), prerelease, not latest | PASS |
| Public files | all three downloaded without signing in: identical; signature VERIFIED with RC.18's trusted key; real-ZIP test | PASS |
| Update discovery (the app's own code, unchanged since RC.18, run on the build host; nothing installed) | RC.17 and RC.18 are offered RC.19; RC.19 and the `-LOCALTEST` versions of RC.18 and RC.19 are up to date | PASS |
| Earlier releases and artifacts | release files of RC.18 on GitHub unchanged; all 51 earlier local release files unchanged | PASS |

| File | Bytes | SHA-256 |
|---|---|---|
| `Carowinds-Operations-0.1.0-rc.19-win-x64.zip` | 79,818,644 | `89e35bd6d98c9453ada3f68507ef7cf196a2c2ec0fad43ae00e682c0cc5ea4fc` |
| `….update.json` | 54,942 | `1bc6048ad73ec1e17748ab6623b9a8496c96deaf8647cbdf216aab8761849cc9` |
| `….update.json.sig` | 216 | `6575551a539cb0c23fac64d55710327444226f741b3dd10000098f4cfeb2f837` |

The later check that the signature is accepted by the trusted keys shows that the right key was used. The comparison of the package with the production key (§4)
stays not performed.

## 10. Later sign-off: RC.18 → RC.19 update on Windows (owner, 2027-01-01)

The owner reported "All 10 passed" for the ten-step checklist, which starts from the published RC.18. Claude did not run or observe the update.

| # | Check | Result |
|---|---|---|
| 1 | RC.18 finds `0.1.0-rc.19`, "Clearer Screens and History Update", without a signature warning | OWNER, passed |
| 2 | Install Update, Restart and Install; the app opens again | OWNER, passed |
| 3 | What's New shows RC.19; About shows `0.1.0-rc.19 (179d1e2)` | OWNER, passed |
| 4 | Text, appearance and Personal Sync settings kept; no error | OWNER, passed |
| 5 | Backup `pre-update-0.1.0-rc.18-to-0.1.0-rc.19` exists | OWNER, passed |
| 6 | A change is still there after a restart | OWNER, passed |
| 7 | Check Online and Create PDF work | OWNER, passed |
| 8 | History shows Changed hours and Pass Perks; a month closes and opens | OWNER, passed |
| 9 | Sync Now with a test folder; no Placement or Morning Message file in it | OWNER, passed |
| 10 | Checking again reports up to date | OWNER, passed |

Not reported: the Windows version and the kind of test computer. Not tested: updates from RC.17 or older inside the app, refused or interrupted downloads of this
release, going back to RC.18 and a real power loss.

## 11. Closure

RC.19 is **complete and frozen**: no file is rebuilt, signed again or replaced, and the tag is not moved. Corrections ship as `0.1.0-rc.20` or later.

Before RC.19 is installed on a computer with operational data: a backup, a test restore, and updating all computers that share a folder together.

Product specification: Updated (release state only). Architecture documentation: Updated (release state only).
