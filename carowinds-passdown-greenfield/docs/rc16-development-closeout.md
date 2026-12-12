# RC.16 development close-out and Claude file tracking cleanup

Status: development close-out complete locally (2026-12-11). Owner-authorized scope: organize and validate the
approved RC.16 development work (Part A) and stop tracking Claude Code-specific files while keeping them on disk
(Part B). Local commits only — nothing pushed, merged, tagged, signed or published. RC.16 is **not** prepared or
released by this record.

Product specification: Updated — §25.2 and the documentation hierarchy now state that Claude Code instruction files are local and untracked (owner decision 2026-12-11); no product behavior changed.
Architecture documentation: Updated — testing guide carries the deterministic commands and the guard wording; architecture overview "Maintenance" no longer points at untracked files.

| | |
|---|---|
| Repository | `KASHO7/Passdown` (local clone; remote not contacted, not assumed current) |
| Branch | `feature/admissions-placement` (Git root is the parent folder; application in `carowinds-passdown-greenfield/`) |
| Starting HEAD | `72f46c8` (Phase 42A record) |
| Close-out commits | `85e3cce` Phase 41B; `d76eee2` guards; `95f66a4` Claude untracking; `2227524` test root-marker fix; `5bf15ac` Windows acceptance + this report. Final housekeeping (§13): `bce68e7` archived Claude skill untracked; `af24841` Phase 42 audit committed; the commit adding §13 |
| Latest published release | `v0.1.0-rc.15` (tag → `19cbf8b`); `v0.1.0-rc.14` (tag → `3d603f0`) — both unchanged |
| Source version | `Directory.Build.props` `<Version>` `0.1.0-rc.15` (not bumped; RC.16 not prepared) |
| `main` | Not touched (`b7723d8` local, `origin/main` `ab603e6` as last fetched) |
| Dirty-tree caveats | At `5bf15ac`: Phase 38A audit staged, Phase 42 audit untracked. After §13: Phase 38A audit **unstaged and untracked** (content unchanged); Phase 42 audit committed (`af24841`) |

## 1. Remaining uncommitted work — resolution

Re-inspected the index and working tree at `72f46c8` before any change.

| Item | State found | Resolution |
|---|---|---|
| Phase 41B Season Pass source, fixtures, tests, spec/architecture lines, phase record, two fixture-builder scripts | Modified + untracked (28 paths) | Reviewed: only approved work — named "<Tier> Pass" options on the combined official page (Silver/Gold/Prestige identities), annual pass vs monthly membership, new-purchase vs renewal distinction, Gold/Prestige official checkout renewal check (owner-approved 2026-12-11, spec §6.1), last-known-good kept on failure, regression tests. Fixtures are sanitized (no tokens, cookies, session ids or personal data). Committed unchanged as `85e3cce` with exact paths. No new pricing functionality. |
| `docs/phase38a-github-repository-file-audit.md` | Staged (A) | Left staged and uncommitted; every commit used `git commit --only` or a temporary index so it was never included. Later unstaged (§13). |
| `docs/phase42-professional-ui-ux-audit.md` | Untracked | Preserved untracked at that point; committed later as `af24841` on owner authorization (§13). |
| Anything not attributable to approved work | None found | — |

## 2. Windows acceptance recorded

Owner feedback only; no checklist item is recorded as individually passed unless reported. Package hashes were
re-verified on disk on 2026-12-11.

| Phase | Owner report | Package | Recorded as |
|---|---|---|---|
| 40D / 40E Admissions Placement (roster, Week grid, performance, picture) | "Admissions Placement works on Windows" | `RC16-Phase40D1-LOCALTEST` (`00aa3e1e…0b08259`), `RC16-Phase40E1-LOCALTEST` (`ce2b9859…22cb0`) and later builds | Overall owner acceptance ([40D §16](phase40d-placement-roster-week-performance.md), [40E §10](phase40e-placement-picture-redesign.md)); no per-item §13/§15/§7 results, no Windows timings |
| 41A Print Shows | Owner used the workflow on Windows during RC.16 development (the §12 preview report came from that testing); later "everything works" on 42A1, which contains Print Shows | `RC16-Phase41A-LOCALTEST`, `RC16-Phase41A2-LOCALTEST`, `RC16-Phase42A1-LOCALTEST` | Functionally observed on Windows, **not** checklist-accepted ([41A §13](phase41a-guest-shows-printing.md)); §10 and §12 re-check steps not reported item by item |
| 41B2 Season Pass and renewal pricing | "works on Windows" | `RC16-Phase41B2-LOCALTEST` (`9e975061…bd30fe`) | Overall owner acceptance ([41B §11](phase41b-season-pass-named-options.md)) |
| 42A focused UX | "everything works" | `RC16-Phase42A1-LOCALTEST` (`f5fe952f6e159ab44bb12397cb86ff8efbff22bb92385d44934b6431f84b0cb4`) | Overall owner acceptance ([42A §21](phase42a-focused-ux-corrections.md)); Narrator, exact scaling measurements and printing benchmarks **not** evidenced |

Not updated by this close-out (no new owner report given): Phase 39 Morning Message (its record holds the
2026-12-10 owner-reported Teams result), Phase 40 and Phase 40C (earlier Placement records; the overall Placement
acceptance above covers the feature as shipped in later packages but not their own checklists item by item).

## 3. RC.16 feature inventory (`v0.1.0-rc.15` → `95f66a4`)

Compared against the RC.15 tag (`19cbf8b`). 179 files changed before this record. Commits on top of the tag that are
**not** RC.16 features: the four docs-only RC.15 release-record commits (`b20f629`, `33f61c0`, `8c853fe`, `3169ec6`),
and the merge `36fe3e7` of `origin/main` (bringing four October 2026 GitHub-web deletions — `e67384b`, `cb00de4`,
`189e283`, `47c975a` — of `CLAUDE.md`, `AGENT_BUILD_SPEC.md` and `.claude` skills, whose files the feature branch
kept; those deletions are only on `main`'s history and are not part of this branch's tree).

| Area | Commits | Source-level content |
|---|---|---|
| Repository hygiene (Phase 38A) | `d6a8efa`, `f90346a` | `.gitignore` tightening; README hygiene and personal-detail redaction |
| Morning Message (Phase 39, approved 2026-12-10) | `df60b38`, parts of `3378235`, `63290e4` | New implementation, not the retired Phase 29–30 Builder: `Application/MorningMessage/*`, `Documents/MorningMessage/*`, `Infrastructure/Preferences/FileMorningMessageStore` (`morning-message-v2.json`), `Infrastructure/Clipboard/WindowsFormattedClipboardWriter`, `Desktop` Morning Message view/view model, `InMemoryMorningMessageStore`; placement picture in the message. No sync channel |
| Admissions Placement (Phases 40, 40C) | `3378235`, `63290e4`, `7f36f54` | `Application/Placement/*` (models, eligibility, location rules, copy planner, import, park day), `Infrastructure/Placement/*` stores and `XlsxPlacementWorkbookReader`, `Documents/Placement/*` (table, image renderer), Placement sidebar section (Week/Day/Month), editors and overview |
| Roster and Week performance (Phase 40D) | `841f0de` | `AdmissionsRoster`, `PlacementRosterStatus`, `FileAdmissionsRosterStore`, Settings → Admissions Roster, roster panel, side-by-side Week grid, held saves, refill-instead-of-rebuild navigation |
| Placement picture (Phase 40E) | `841f0de` | Adaptive picture in `PlacementImageRenderer`, date title |
| Print Shows (Phase 41A) | `e3913e3`, `646c032`, `1725350`, `fe6b428`, `8a8ecc2` | `Documents/Shows/GuestShowSchedule*`, `GuestShowsPrintView`/view model, titled save-dialog overload (`IPdfSaveFilePicker`), regression tests for both previews |
| Season Pass and renewal pricing (Phase 41B) | `85e3cce` | `PassOfferInterpreter` named options, `SeasonPassCheckoutRenewals` (one anonymous official checkout request per verified Gold/Prestige pass), `SeasonPassCatalogSource` wiring |
| Phase 42A UX corrections | `10439c3`, `7c78092`, `ada86cd`, `70247c7`, `92680d6`, `72f46c8` | Shared copy/print error style (UX-03), Dashboard Daily Feature math via the shared renderer (UX-02), print summaries for Shows/Season Passes (UX-01), names on closed-location Week cells (UX-05) |
| Tests and reliability | across the above, plus `d76eee2` and this record | 36 test files added, 21 modified since RC.15; guard changes in §6 |
| Documentation and development tooling | across the above | Phase records 39–42A, architecture guides, spec sections; `tools/visual-fixtures` (4 files), `tools/perf-benchmarks` (3), `tools/research` fixture builders (2) |

No unrelated or unfinished feature was found in the branch. Manager workflow remains absent. The Phase 42 audit
document (untracked) is a plan, not an implemented feature.

## 4. Compatibility review (verified in source)

| Contract | Result |
|---|---|
| SQLite schema | 18, latest `Migration0018CreateOfficialReferenceDocumentsTable`; no migration file changed since RC.15; `Rc11MigrationSafetyTests` asserts no `Migration0019` |
| Personal Sync format | Envelope 1; `Infrastructure/PersonalSync` unchanged since RC.15; no new sync channel (Morning Message sync stays retired) |
| Draft serialization | `AssociateDraftPayload.CurrentSchemaVersion` 4 (unchanged) |
| Finalized History snapshots | `FinalizedPassdownSnapshot.CurrentSchemaVersion` 2 (unchanged) |
| Existing local settings | Unchanged; new local-only JSON files under the local application data folder (never a sync folder): `admissions-placement.json`, `admissions-placement-rules.json`, `admissions-roster.json`, `placement-display.json`, `morning-message-v2.json`, each format version 1 with a newer-version refusal |
| Weather caching and preferences | `Infrastructure/Weather`, `Application/Weather` unchanged since RC.15 |
| Pricing history | Existing reconciliation and identities; 41B keeps last-known-good when a tier or the checkout cannot be read |
| Official retrieval restrictions | One added request type on the already-used official accesso host, owner-approved and recorded in spec §6.1; no third-party source; selecting a date still never retrieves |
| Native Windows printing | `Infrastructure/PdfOutput` unchanged; Print Shows uses the existing preview/print/save path |
| Update signing and versioning | `src/Carowinds.Passdown.Updater`, `Infrastructure/Updates`, `tools/update-signing`, `packaging/` unchanged since RC.15; version still `0.1.0-rc.15` |

`DocumentedSchemaVersionTests` (repository guard) confirms the documented versions equal source. No migration or new
format version was introduced by this close-out.

## 5. Claude-specific file inventory (Part B)

`git ls-files` before cleanup, classified:

| Path | Class | Action |
|---|---|---|
| `CLAUDE.md` (Git root) | A — Claude-only instructions | Untracked, kept on disk |
| `carowinds-passdown-greenfield/CLAUDE.md` | A | Untracked, kept on disk |
| `carowinds-passdown-greenfield/.claude/rules/` — architecture, desktop-ui, documentation, pdf-and-printing, performance, persistence-and-sync, release-and-security, retrieval, testing (`.md`, 9 files) | A | Untracked, kept on disk |
| `carowinds-passdown-greenfield/.claude/skills/` — build-and-test, pdf-design, phase-review, retrieval-source, ui-polish (`SKILL.md`, 5 files) | A | Untracked, kept on disk |
| `docs/archive/claude-skills/ui-polish-legacy-staged-as-pdf-design.md` | D — owner review → A | **Superseded (§13): untracked in `bce68e7` on owner instruction.** Originally kept tracked: Archived historical evidence, hash-checked by `HistoricalDocumentIntegrityTests`; untracking it would require weakening an integrity guard. Owner may decide separately |
| `packaging/windows/release-content-rules.json` (`CLAUDE.md`, `.claude` in the forbidden-package lists) | B — release infrastructure | Kept: it keeps Claude files out of release ZIPs |
| `ReleasePackageValidationTests` `[InlineData("CLAUDE.md")]` | B | Kept: tests that exclusion |
| Source/test comments citing "CLAUDE.md" (about 40 files) and two packaging script comments | C — application source | Kept unchanged; prose citations only, no build/runtime dependency. They now cite a local, untracked document |

All 16 untracked files were regular `100644` files (no symlinks, no executables) with no credentials, tokens or
keys. No hooks, settings, commands, agents or MCP configuration were tracked. Untracked local-only Claude files
already ignored before this change: `.claude/` at the Git root (skills folder only), `.claude/worktrees/` (Claude
Code worktree, via `.git/info/exclude`), `.DS_Store` files.

Pre-cleanup SHA-256 checksums and `stat` permissions of the 16 files were recorded; after cleanup all 16 match and
permissions/sizes are identical. A tar copy was kept in the session scratchpad only (not a durable backup; the files
remain on disk and in Git history).

## 6. Dependency audit and guard changes

| Dependency | Kind | Change |
|---|---|---|
| `CurrentDocumentationReferenceTests` read `CLAUDE.md` (required) and `.claude/rules`, `.claude/skills` (required five skills) | Required the files to exist | Claude files validated only **when present**; tracked current documents still checked strictly; the "five skills" count dropped. Test count unchanged |
| `RealWindowPartitionGuardTests` read `.claude/skills/build-and-test/SKILL.md` (required) | Required the file to exist | The tracked testing guide now carries the deterministic commands and must exclude and run alone every run-alone class (stronger than before); the local skill is checked the same way when present |
| `Rc11MigrationSafetyTests.DesktopApp_RegistersExactlyTheRc11MigrationList` located the repository root by `CLAUDE.md` | Required the file to exist (found only by the clean-clone run) | Uses the shared `RepositoryFiles` locator (`CarowindsPassdown.slnx`); assertions unchanged |
| Tracked docs linking or back-ticking `CLAUDE.md` / `.claude/…` (README, docs index, architecture overview, archive index, template, spec) | Guard-checked references | Reworded to describe the files as local and untracked |
| Build scripts, release tooling, update signing, GitHub Actions | — | None depend on Claude files (comments only); no CI workflow exists in the repository |

No guard checks Git *tracking* of Claude files. No security or release-integrity check was weakened.

## 7. `.gitignore`

Added to the Git-root `.gitignore` (unanchored, so nested copies are covered): `CLAUDE.md`, `CLAUDE.local.md`,
`.claude/`, `.mcp.json` (§13 later narrowed `.mcp.json` to the two project roots and added the archived-skill folder). Phase 38A protections in `carowinds-passdown-greenfield/.gitignore` are unchanged.
`git check-ignore -v --no-index` confirms: both `CLAUDE.md` files, `.claude/rules/*`, `.claude/skills/*`,
`.claude/settings.local.json`, nested `CLAUDE.local.md` and `.mcp.json` are ignored by the new rules; `*.db`,
`*.log`, `*.pfx`, `LOCAL-ONLY-*`, `/artifacts/`, `/coverage/` still ignored by Phase 38A rules; source, tests,
fixtures, packaging, tools, the spec, this record and `docs/archive/claude-skills/` remain trackable;
`git ls-files -ci --exclude-standard` lists no tracked file matching an ignore rule. On macOS (`core.ignorecase`)
`CLAUDE.md` also matches `claude.md`; no such project file exists.

## 8. Historical limitation

Untracking does not erase these files from earlier commits, the `v0.1.0-rc.14` / `v0.1.0-rc.15` tags, their source
archives or anything already downloaded. That is accepted for this milestone. No history was rewritten (no
filter-repo, BFG, force-push, history-erasing rebase, tag or release-asset replacement). One unpushed commit created
during this close-out was amended once, minutes after creation, to include the 16 index removals the first attempt
had missed; nothing published was affected.

## 9. Validation

Clean-clone run: `git clone --no-hardlinks` of the local repository at `95f66a4` into a scratch folder with **no**
Claude files, then the documented commands (macOS; not Windows validation; LiveSmoke excluded).

| Check | Result |
|---|---|
| Clean Release build (fresh clone, no `bin`/`obj`) | `dotnet build CarowindsPassdown.slnx -c Release`: **0 warnings, 0 errors** |
| Domain | 504 passed |
| Application | 1,608 passed |
| Infrastructure | 1,558 run: 1,557 passed, **1 failed** — `Rc11MigrationSafetyTests.DesktopApp_RegistersExactlyTheRc11MigrationList` (repository root located by `CLAUDE.md`, absent in a clean clone). Fixed (§6); re-run: **1,558 passed** in the working tree and in the clean clone at `2227524` and later |
| Documents | 715 passed |
| Ui.Tests mixed partition | 2,348 passed |
| Run-alone real-window classes | `OperationsCalendarViewTests` 35, `Phase15ERealWindowLayoutTests` 171, `RealWindowStartupTimingTests` 2, `SpellCheckNavigationLifecycleTests` 7, `Phase21DMathEditorWindowTests` 4, `Phase33PreviewWindowTests` 63 — all passed |
| **Deterministic total** | **7,015 passed, 0 failed** after the fix (baseline 7,015 at Phase 42A, which ran with the 41B working tree present; no tests added or removed by this close-out) |
| Repository guards | **31 passed** — with local Claude files present (working tree) and without them (clean clone) |
| Placement, Print Shows, Season Pass/renewal, Phase 42A regressions | Included in the totals above (Application/Infrastructure/Documents/UI partitions); no failures |
| Packaging checks | `ReleasePackageValidationTests` and release-content rules pass in the Infrastructure partition; `packaging/` and `tools/update-signing` unchanged since RC.15. No package was built (not authorized; `RealReleaseZip` needs a built ZIP) |
| Live official-site tests | Not run (opt-in only) |

## 10. Contributors without Claude Code

A clone builds, tests and packages from tracked files: build and test commands are in
[architecture/testing-and-performance.md](architecture/testing-and-performance.md#deterministic-test-commands), product
rules in `AGENT_BUILD_SPEC.md`, current design in [architecture.md](architecture.md), release workflow in
[release-strategy.md](release-strategy.md). What a non-Claude contributor no longer gets from the repository: the
Claude rule files' condensed checklists and the five skills' step lists. Their essential, mechanically checked parts
(test partitions, documentation links, schema versions, phase-record status lines, dependency graph) are enforced by
the repository guards. Source comments that cite "CLAUDE.md" now point at a local document.

Discrepancy found here (local `CLAUDE.md` said Morning Message is retired, contrary to spec §4.3/§24) — resolved in
§13 by correcting the local, untracked file.

## 11. Release readiness and remaining gates

Ready locally: approved development work committed; deterministic suite and guards pass from a clean clone; clean
Release build 0 warnings / 0 errors.

Remaining before RC.16 (each needs separate owner authorization): version bump to `0.1.0-rc.16` and What's New;
release notes (including the outstanding item lists above and the RC.15 D-2 note policy); whether to track the
now-untracked Phase 38A audit document; merge/push strategy (§13.4 — conflict-free, keeps `AGENT_BUILD_SPEC.md`);
signed release build and manifest; Windows release-candidate validation of the integrated build, including the
Placement/Print Shows/42A checklist items that were not reported item by item and an RC.15 → RC.16 update test;
owner approval; publication.

## 12. Git state at close

Branch `feature/admissions-placement`; commits listed in the header table; not pushed, merged, tagged, signed or
published. `v0.1.0-rc.14` → `3d603f0` and `v0.1.0-rc.15` → `19cbf8b` unchanged; `main` unchanged; RC.15 release
assets and manifests under `artifacts/releases` untouched. Final state after the housekeeping pass: §13.6.

## 13. Final repository housekeeping (2026-12-11, second owner-authorized pass)

Preflight at `5bf15ac`: branch `feature/admissions-placement`; index held only the staged Phase 38A audit; the
Phase 42 audit was untracked; no other change.

### 13.1 Archived Claude skill

`docs/archive/claude-skills/` held one file, `ui-polish-legacy-staged-as-pdf-design.md` (blob `83d7eaa`): an older
*UI Polish* Claude skill text — Claude-only development instructions, no application or release material.
`HistoricalDocumentIntegrityTests` protects three archived files by Git blob id; the other two
(`docs/archive/original-greenfield-build-spec.md`, `docs/architecture/architecture-history.md`) are not Claude
material and keep their unconditional checks, as does the archive README listing check.

- Pre-cleanup: SHA-256 `60b75d29…8480bebd`, `-rw-r--r--`, 6,203 bytes, regular file, no credentials.
- `git rm --cached` (`bce68e7`); the file stays on disk, unchanged (hash re-verified); ignored by
  `/carowinds-passdown-greenfield/docs/archive/claude-skills/` in the Git-root `.gitignore`.
- Guard change: that one theory case became `LocalArchivedClaudeSkill_WhenPresent_MatchesItsArchivedGitBlob`, which
  checks the same blob id when the local copy exists. Guard and suite counts are unchanged (31 / 7,015).
- `docs/README.md` and `docs/archive/README.md` now describe the folder as local-only (no link a clean clone cannot
  resolve).

### 13.2 Remaining tracked Claude files and ignore rules

No tracked path is a `CLAUDE.md`, `CLAUDE.local.md`, `.claude/` file, `claude-skills/` file or `.mcp.json`. Tracked
files that only *mention* Claude remain, by design: `AGENT_BUILD_SPEC.md`, architecture and phase/release records,
the README, source/test/tool comments citing "CLAUDE.md", `.gitattributes`/`.gitignore` comments, and
`packaging/windows/release-content-rules.json` (keeps Claude files out of release packages). `.mcp.json` is now ignored
only at the two project roots (`/.mcp.json`, `/carowinds-passdown-greenfield/.mcp.json`), where Claude Code reads it,
so an unrelated file of that name elsewhere would not be hidden. `git ls-files -ci --exclude-standard` lists nothing.

### 13.3 Local Claude instruction corrections (untracked; not added to Git)

Against spec §4.1–§4.4, §6.1, §12.1, §24, §24A:

- `CLAUDE.md` (application folder): "Morning Message is retired" replaced — only the Phase 29–30 Builder and its sync
  channel are retired; the new Morning Message is approved; sync stays off without explicit approval. Added a dated
  "Current product state" section: branch and version, approved RC.16 development features (Morning Message,
  Admissions Placement with Roster/Week/picture, Print Shows, Season Pass named options and checkout renewals, Phase
  42A) as approved but unreleased, overall-only Windows acceptance, compatibility versions (schema 18, envelope 1,
  draft 4, snapshot 2; local JSON stores v1), and that Claude files are local and untracked.
- `.claude/skills/phase-review/SKILL.md`: the same Morning Message correction.
- Reviewed with no stale statement found: root `CLAUDE.md`, the nine rules, the other four skills.
- These two files now differ from the §5 checksums intentionally; the other 14 match, all permissions unchanged.
  Pre-edit copies were kept in the session scratch folder only.

### 13.4 Phase 38A and Phase 42 audit documents

- `docs/phase38a-github-repository-file-audit.md`: unstaged with `git restore --staged`; content unchanged (SHA-256
  `ceda0fb9…f0dd7` before and after, blob `f15de37`). Now an **untracked local file**, not committed, not deleted.
- `docs/phase42-professional-ui-ux-audit.md`: reviewed — both status lines present and valid, no personal or
  sensitive data (fixture names are synthetic), relative links resolve, Mac-only evidence stated, screenshots
  described as ignored `artifacts/` files. A dated record note was added at the top (not re-audited after 42A; which
  findings 42A addressed; screenshots not in the repository; 38A audit now untracked). Findings unchanged. Committed
  as `af24841`; no screenshots or review artifacts committed.

### 13.5 Proposed merge strategy (not performed)

Facts (remote-tracking refs last fetched 2026-11-28; fetch again before acting):

- `origin/main` = `ab603e6`, the GitHub merge of PR #9 (`feature/passdown-redesign` at `36fe3e7`). Its tree equals
  `36fe3e7`'s tree. The October 2026 GitHub-web deletions (`e67384b`, `cb00de4`, `189e283`, `47c975a`) were already
  resolved in `36fe3e7`, which kept `CLAUDE.md`, `AGENT_BUILD_SPEC.md` and the skills; they cannot re-apply.
- Merge base of this branch and `origin/main` is `36fe3e7`; `origin/main` has no content change since it.
- `git merge-tree --write-tree HEAD origin/main`: **no conflicts**, and the resulting tree is identical to this branch's
  tree (`75c1882` at `af24841`).
- Relative to `origin/main`, this branch adds 117 files, modifies 59 and deletes exactly 17 — the 16 Claude
  instruction files and the archived Claude skill. No test, source, spec, architecture or release file is deleted;
  `AGENT_BUILD_SPEC.md` stays.
- Local `main` (`b7723d8`) is an ancestor of `origin/main`.

Recommendation, when the owner authorizes it: (1) `git fetch` and recheck that `origin/main` is still `ab603e6`; if
it moved, inspect the new commits first. (2) Push `feature/admissions-placement` and merge it into `main` through a
GitHub pull request (a merge commit, no squash or rebase, so phase commits and the tagged history stay intact).
Expected conflicts: none; if any appear, keep this branch's version of source, tests, `AGENT_BUILD_SPEC.md`,
architecture docs and packaging, and keep the Claude files deleted. (3) Do not move or recreate tags; RC.14/RC.15
tags and assets are unaffected by a merge. (4) Fast-forward local `main` afterwards.

Hazard for this machine and every other clone: the Claude files are tracked in `origin/main`, `v0.1.0-rc.15` and all
older commits. Checking out any of those in a working tree and then returning to this branch makes Git delete the
local, now-ignored copies (Git treats ignored files as replaceable). Pulling the merged `main` into a clone that still
tracks them deletes them there too. Before any such checkout or pull, copy `CLAUDE.md`, `.claude/rules`,
`.claude/skills` and `docs/archive/claude-skills` somewhere outside the repository, or inspect old commits with
`git show` / a separate worktree instead of switching branches.

### 13.6 Validation and final state

Fresh `git clone --no-hardlinks` of the local repository at `af24841`; `find` confirmed no `CLAUDE.md`, `.claude`
or `claude-skills` in it. macOS, not Windows validation; LiveSmoke not run; no package built.

| Check | Result |
|---|---|
| Clean Release build (fresh clone) | 0 warnings, 0 errors |
| Domain / Application / Infrastructure / Documents | 504 / 1,608 / 1,558 / 715 passed |
| Ui.Tests mixed partition | 2,348 passed |
| Run-alone real-window classes | 35 / 171 / 2 / 7 / 4 / 63 passed |
| **Deterministic total** | **7,015 passed, 0 failed** (baseline 7,015; the archive guard change kept the count) |
| Repository guards | **31 passed** in the fresh clone, and 31 in the working tree with the local Claude files present |

Final state: no Claude-only file is tracked. Local-only (ignored, on disk): both `CLAUDE.md` files, the nine
`.claude/rules`, the five `.claude/skills`, `docs/archive/claude-skills/`, plus the untracked
`docs/phase38a-github-repository-file-audit.md`. Still present in historical commits and tags (not erased):
all of these Claude files, in every commit up to `5bf15ac`/`95f66a4`, `origin/main`, and `v0.1.0-rc.14`/`rc.15`.
Nothing pushed, merged, tagged, signed or published; version `0.1.0-rc.15`; RC.14/RC.15 tags and assets unchanged.

## 14. Later: RC.16 release preparation (2026-12-11)

Started on owner request after this close-out: version `0.1.0-rc.16` (`c5fb188`), packaged guides (`50b908d`, release
source), unsigned staging ZIP and signing dry run; RC.16 was then published (2026-12-12 UTC), accepted by the owner through the
genuine RC.15 → RC.16 Windows update and closed. See [releases/rc16-release-preparation.md](releases/rc16-release-preparation.md) §21–§23.
