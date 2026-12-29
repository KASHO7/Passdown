# Phase 43D3A — Placement architecture conformance corrections and recovery safety

Status: **implemented and validated on the development computer; awaiting owner review.** Targets RC.17.
Started from `26a8162a5f6c2f6cfc26be07b4ff7cc12bdb5f7d` on `feature/placement-insights`. Placement synchronization stays switched off in the app: nothing can open its screens, and no Windows gate is complete.

## 1. Location consolidation: design (written before the code)

### 1.1 What was wrong

In Phase 43D3, "one location" changed the local id table, so this computer published its own history under the **other** location's id.
The original identity was lost, and a late file or a restore brought the original location back next to the combined one, with the same
assignment under both.

### 1.2 Representation

| Question | Answer |
|---|---|
| What is stored | One more setup field: `place/<original id>/same-as` = the id of the location it was combined with |
| Original id, assignments, rules | Unchanged. Every computer keeps publishing its history under its own original id |
| Whose decision | The field's version names the computer and its edit number, like every other field |
| Canonical identity | The lowest id of all locations linked together. The value must be a lower id than the field's own, so a cycle is impossible |
| Does a publication refer to a combined location | Yes, when its id has the field or is named by one. No name is ever compared to find out |
| Later than, or without, the decision | The field stays in the records of every computer, so an original file that arrives late joins the same location |

**Stop conditions checked.**

| Condition | Result |
|---|---|
| New format version | Not needed. Phase 43C §10 requires version 1 to keep and republish a field it doesn't recognize, and reserves a new version for a *change of meaning*. No existing field changes its meaning: `day/…/<original id>/open` is still that original location's own value. An earlier build would show two locations, which is the safe default |
| New local format, schema change | None. The three local files, the state file and the database keep their formats |
| Loss of provenance, destructive rewriting | Records and published files keep each original id, value and version. See §1.4 for the local file |
| Automatic consolidation | Never. A name only lists a *possible* pair |
| Incompatible decisions | See §1.5 |

### 1.3 What the combined location shows

For each entry (for example Opening on one date) the values of all linked locations are looked at together:

| Originals have | Result |
|---|---|
| Only one has an entry | Shown. A blank in older data is no entry, so it is not a clear |
| The same value | Shown once. Both originals stay in the records |
| Different values, also an intentional clear against a name | One conflict. Nothing is chosen; each computer keeps what it shows |
| Closed on one, names on the other, neither knowing the other | One conflict, as for a single location |
| Different operating rules | One conflict about the whole rule. Rules are never mixed |
| Colour, order | Chosen the same way on every computer (decision D4) |

An edit or a decision made on the combined location is recorded for every original whose value it replaced, with that original's own
version. A later file therefore can't bring an older value back, and an edit made elsewhere without knowing it stays a conflict.

### 1.4 The local Placement file

A computer that has one of the originals keeps it under its present local id; nothing is renumbered. A computer that has **several** of
them shows one: the others' entries move into that row, in one write, only if nothing changed meanwhile and no unsaved entry refers to
them. A backup is made first, also when the decision came from another computer. Every original stays under its own id in this computer's
records and in the sync folder.

### 1.5 Several decisions

A decision says "these two are the same place". There is no recorded decision "these are different": cancelling records nothing. Two
decisions made without knowledge of each other therefore never contradict: both are kept and both hold, so `A = C` and `B = C` give one
location. Nothing is picked and nothing is discarded. Whatever differs in the three histories becomes a conflict to decide.

### 1.6 What can be taken back

| When | What happens |
|---|---|
| Before confirming | Cancel. Nothing was recorded |
| Interrupted while being applied | The next pass finishes it |
| Restoring a backup on this computer | Its local files go back. The decision stays in the sync folder and on the other computers |
| This computer joins again after a restore | The decision is recognized; no second location appears |
| Undoing it on every computer | Not offered. It would need a new owner decision |

Built-in locations have the same id on every computer and can't be combined.

## 2. Review findings and what was done

The read-only conformance review of Phase 43D3 found these points. The original implementation is not called conforming where the review found otherwise.

| Finding in 43D3 | Now |
|---|---|
| "One location" published this computer's history under the other location's id; the origin was lost and a late file or restore split it again | §1 |
| "Undone by restoring the backup" was said of combined locations | Not true of any version. Corrected in the screens and in the 43D3 record |
| "One person" merged two roster entries | Removed (§5) |
| A folder with the known identity counted as *moved* when the old place merely could not be opened | Must be confirmed (§6) |
| Damaged backups were never removed and were not distinguished clearly | §8 |
| An interrupted restore was known only to synchronization; ordinary Placement would have shown a mix of old and restored files as complete | §9 |
| When Windows refused both ways of replacing a file, only the first error was reported | §10 |
| Missing regression tests; interface points | §11, §12 |

Found during this phase, and fixed:

- **After a verified move with nothing to publish, the new path was not saved.** A later copy was then judged against the first place and accepted as confirmed. Found by a new test.
- **Backups made in the same second had no certain order once a description was unreadable,** so the wrong damaged one could be kept. Seen as an intermittent test failure in the full run. The running number is now part of the folder name; the test then passed 40 of 40.

## 3. Owner decisions (2026-12-20, Phase 43D3A brief)

| # | Decision |
|---|---|
| 1 | Same-named locations: explicit historical consolidation is allowed. Never automatic |
| 2 | Same-named employees: identity confirmation waits for Placement Insights |
| 3 | Changed sync folder: confirmation is needed only when the old folder can't be checked. Protections for a different, copied or reset folder stay |
| 4 | One damaged backup is kept in addition to five usable ones |
| 5 | Placement Sync may be used independently of existing Personal Sync |

Also approved: more restore safety, better diagnostics, the missing tests and the interface corrections.

**Replaced requirements.** Only to this extent:

| Earlier text | Replaced by |
|---|---|
| 43C §8.2 case 6, §9.1, §10: a name on two roster entries is proposed as one person | Decision 2: both are kept; rename or deactivate |
| 43C §8.2 case 7: a same-named place is proposed as one | Decision 1: offered with a preview, separate by default, also after the first comparison |
| 43C §8.3 and D8: the latest five backups | Decision 4: five usable plus one damaged |
| 43D3 §5 "moved" | Decision 3 (§6) |
| 43D3 §12 | §1 and §5 here |
| 43D2B §31 `person/<id>/same-as` | Never written any more; an existing one is carried but has no effect |

## 4. Combining two locations: what the user does

Offered for two locations with one name, in the first comparison and later. Built-in locations can't be combined, and a name is never taken as proof.

The preview shows for each location where it was found, its assignments and dates, whether it is hidden and whether it has an operating rule; then what there would be afterwards, what is the same, every entry that differs, and that it applies to every computer. No internal ids are shown. Neither answer is preselected. The button names the choice.

The confirmation is tied to a hash of everything both locations have. If anything changed, nothing is combined and the new preview is shown. **They are different places** and **Cancel** record nothing. A backup is made first. With more than two of one name, they are combined two at a time.

**Interpretation to confirm.** The brief asks to stop if competing consolidation decisions can't be represented safely. They can: each decision only says "one place", and all of them hold (§1.5). No winner is chosen. What differs becomes conflicts.

**Interpretation to confirm.** A computer that already has rows for several of the originals shows one row afterwards (§1.4). That changes its *local* Placement file, after a backup. It waits while an unsaved entry refers to one of them. Nothing is rewritten in the records or the folder.

**Identity for Placement Insights.** An assignment is identified by date, canonical location id and field. The record also keeps the original location id of every value. Insights must count by the first and may show the second. Insights itself is not implemented.

## 5. Employees

- Two roster entries with one name both stay, with their own ids, roles and status. The names in saved placements are never rewritten.
- Each computer shows its own entry, because the roster allows a name once (spec §24A.14). The issue stays open until one is renamed. **Make inactive** is possible too, but doesn't settle it.
- An entry that arrives with contradictory role or status starts with the least permission: not eligible for Admissions One until it is decided. Admissions One stays Supervisor & Above.
- No "one person" answer, alias or name mapping is created. A `person/…/same-as` record from a development test has no effect.

**Left for Placement Insights.** Saying that two entries, or a saved text and an entry, are one person. It needs an owner-confirmed list beside the unchanged text, as described in Phase 43C §10. Until then two entries with one name can't be joined, only told apart.

## 6. Recognizing a moved folder

The identity alone proves nothing, because a copy has it too. A move is accepted only with all of this evidence:

1. The same folder identity.
2. Every file this computer last published is there, in its latest version.
3. The old place can be looked at now, and the folder is no longer in it.

| Found | Result |
|---|---|
| All three | Moved; goes on, and the new path is remembered |
| The old place can't be looked at (drive removed, access refused), or something else is there | Must be compared and confirmed |
| The old folder is still there | A copy; compare and confirm |
| Other identity, or reset | Compare and confirm, as before |
| Can't be opened | Unavailable. Never taken for empty |

Until confirmed, nothing is read into Placement and nothing is written there. Links to folders are followed to the real place.

## 7. Independent of Personal Sync

Placement takes only the folder layout, the folder's identity file and the atomic file writer from Personal Sync. It doesn't read or change its settings, records or schedule. The manifest is unchanged. Tested with all four combinations of on and off, and by a source check that fails if Placement starts using Personal Sync's settings or records.

Proposed for 43D4: a separate **Sync Admissions Placement** setting with its own state, off by default, using the chosen sync folder. A folder can be chosen when Personal Sync itself is off. Turning either off doesn't change the other. Turning Placement off stops passes and deletes nothing.

## 8. Backups

- Kept: the five newest usable and the newest damaged one, per Windows user and computer. Any backup that an unfinished step needs is kept in addition.
- A usable backup is removed only after a newer one was validated. Damaged ones never push a usable one out.
- A damaged backup says "Damaged — cannot be restored." and has no active button.
- A folder with a file this app didn't write is left alone, as is anything else in the backup folder.
- One that can't be read *right now* isn't treated as damaged. One that can't be removed is tried again next time.
- The log has numbers only, never names. Removal is ordinary deletion; secure erasure is not claimed.

## 9. An interrupted restore

Before the first file is replaced, a note `restore.json` is written; it is removed when all three files are in place. While it is there:

| Where | What happens |
|---|---|
| Comparing, confirming, passes, decisions, publishing | Refused; nothing changes |
| Ordinary Placement | Shows no names and saves nothing. Says what happened and offers **Finish restoring** |
| Morning Message | Leaves the placement picture out and says why |
| Admissions Roster | Read again once the restore is finished |
| Placement was changed meanwhile | Finishing doesn't overwrite it. **Back up and restore again** saves it in a backup first |
| The note can't be read | Counts as unfinished. A backup must be chosen again |

Entries that were not saved yet survive the restore. The app registers only `IPlacementRestoreRecovery`, which can finish a restore that was started, and nothing else: it can't compare, confirm, combine or synchronize. As a restore can't be started in the app yet, this can't be reached by an ordinary user before 43D4.

**Limit.** When the note can't be read, the list of backups is needed, and it can't be opened in the app before 43D4. Roster edits in Settings remain possible during an unfinished restore; they are protected like any other change made meanwhile.

## 10. Publishing on Windows

The Phase 43D2B1 method is kept: an ordinary replace, then a POSIX rename if Windows refuses with error 5 or 32. New: both error numbers are reported; a Windows without the call, or a process that isn't 64-bit, counts as one more refusal. The file that is there is never deleted or shortened first, and a pass never says *Completed* while a required file is pending. No file name content or employee name is logged.

## 11. Screens

Corrected: the choice between two values when a combined location shows the other computer's one ("Keep the value shown here now" / "Use the value entered on this computer" — both used to read "Keep this computer's value"); a save button that ended 7 px outside a 960-wide window with many conflicts; the field for a new name opened below the visible part; long location names; the order of the two locations; "Newest first" for backups; labels, focus order and keyboard use.

128 pictures were made with synthetic data: 32 scenes in Light and Dark at 1280 × 860 and 960 × 640. They are in `artifacts/design-review/phase43d3a/` (not in Git). The 14 new scenes were looked at in all four versions; the 18 earlier scenes again in one version each after the last change. These are renderings on macOS. **Windows scaling, Narrator and high contrast are not verified.**

## 12. Tests

| New | Cases |
|---|---|
| `PlacementLocationConsolidationTests` | independent, equal and different values, clears, closed and names, rules, late and repeated files, three computers, random delivery orders, restore |
| `PlacementSyncConformanceTests` | folder evidence, duplicates and Admissions One, backups, restore stopped at five stages, boundary with Personal Sync |
| `Phase43D3APlacementConformanceTests` | preview and confirmation, ordinary Placement and Morning Message during a restore, wording |
| `Phase15ERealWindowLayoutTests` (Sync) | fit at both sizes, long names, keyboard and focus |
| `RetiredMorningMessageCompatibilityTests` | four on/off combinations |

| Changed or removed | Why |
|---|---|
| Removed: `Saying_two_locations_are_one_compares_again`, `An_answer_that_two_locations_are_one_is_undone_by_a_restore` | They asserted the behaviour decision 1 replaces, and the second a claim that was wrong. Replaced by the consolidation and restore tests |
| Removed: `Two_people_with_one_name_need_a_different_name…`; engine theory "one person / two people" | Decision 2. Replaced by `The_same_name_added_on_two_computers_stays_two_records_until_one_is_renamed` and the roster tests |
| Changed: `The_app_neither_registers_nor_uses_the_engine` | Names three more source files, and now also checks that the registered restore service can't synchronize |
| Changed: damaged-backup text, "settle everything" | New wording; a roster entry needs a new name |

Everything else is kept unchanged. 412 random delivery orders of the consolidation simulation passed once; 12 stay in the suite.

| Partition | Passed |
|---|---|
| Domain / Application / Documents | 517 / 1,634 / 730 |
| Infrastructure | 1,853 |
| UI, shared process / run alone | 2,467 / 318 |
| **Total** | **7,519 passed, 0 failed, 0 skipped** (7,416 before) |

Repository guards 31 of 31. Release rebuild: 0 warnings, 0 errors, also for the four tools. Live website tests were not run. The known Personal Sync lost-edit defect was **not** repaired.

**Engine check program on macOS: 14 of 14**, five times. Its ten earlier checks are unchanged; four are new (combining, unverified folder, backups, a restore killed part-way — 12 of 12 kills fell inside the restore and were recovered).

## 13. Performance (macOS, Arm64, Release; not Windows evidence)

Medians in ms; single runs marked *. Synthetic.

| 1,000 dates, 2,200 conflicts | 43D3 | Now |
|---|---|---|
| Compare | 254 | 274 |
| Backup, combine, publish * | 902 | 1,010 |
| List open conflicts | 99 | 117 |
| Save one answer | 275 | 320 |
| List and check the backups | 1.1 | 1.2 |
| Restore, with a backup first * | 150 | 159 |

| Two locations with one name | 200 dates each, 100 differ | 1,000 dates each, 500 differ |
|---|---|---|
| Compare, with the preview | 61 | 309 |
| Preview later | 27 | 134 |
| Combine, with a backup * | 141 | 496 |
| The other computer takes it in * | 108 | 503 |
| A late file from before * | 44 | 189 |
| A pass with nothing new | 40 | 188 |
| Check a moved folder | 25 | 120 |
| Check for an unfinished restore | 0.01 | 0.01 |

8 to 18% slower than 43D3 for the largest case, in exchange for the added checks; all of it runs off the interface thread.

## 14. Test programs

Built from `57e8f59` (code as in `50c8817`) with `build-check.sh` and `build-preview.sh`. Not in the app package. They use made-up names in a new temporary folder and simulated sync folders; no app data, OneDrive, network or credentials. Only the `.exe` is needed. Unsigned, so Windows may ask.

| File under `artifacts/` | Size (bytes) | SHA-256 |
|---|---|---|
| `placement-sync-check/RC17-Phase43D3A/Carowinds.PlacementSyncCheck.exe` (x64) | 86,978,633 | `834eb8b54cd110431946340c9a7b72e1750f1e63cf3d9445926e4ee3a3a5f4e3` |
| `placement-sync-check/RC17-Phase43D3A/arm64/Carowinds.PlacementSyncCheck.exe` | 95,051,865 | `4a364d982980bcd7c40aa19175daf318cbeb6ceae722c386a48f12397524d7df` |
| `placement-sync-preview/RC17-Phase43D3A/Carowinds.PlacementSyncPreview.exe` (x64) | 140,692,880 | `c691e5958694f9f9a55865d32101e21c2cf7364ed5be79f8bdaa48bd4cc6ce91` |
| `placement-sync-preview/RC17-Phase43D3A/arm64/Carowinds.PlacementSyncPreview.exe` | 144,629,166 | `ade68fe5a4ea109e384828beffb621bfda8c41b7c1d955bb06bb3173368b8845` |

**Engine check.** Copy the x64 file to a folder on the Windows computer and run it. It takes under a minute. The first lines must say version 4 (Phase 43D3A). Expected: fourteen lines that start with `PASS`, then `All 14 checks passed.` On an Arm computer run the Arm64 file too; its `Program:` line must say `(native)`. If a line says `FAIL`, please send the whole output.

**Preview.** Run the x64 file and follow §16. On macOS the same source prepared all twelve scenarios, finished the interrupted restore from the Placement section and drew its window. The four Windows files have not been started.

## 15. Application package

| Item | Value |
|---|---|
| Label | `RC17-Phase43D3A-LOCALTEST` |
| Built from | `57e8f59`, clean apart from the untracked Phase 38A audit document (not packaged) |
| Version shown in About | `0.1.0-rc.17-LOCALTEST.phase43d3a` (read back from the packaged program) |
| ZIP | `artifacts/local-test/RC17-Phase43D3A-LOCALTEST/LOCAL-ONLY-RC17-Phase43D3A-LOCALTEST-win-x64.zip` |
| SHA-256 | `483ca7c5d53a75c13d6f2b2f855d25f1a5c1d1772e175cab719a3a424186cafe` |
| Size | 78,245,506 bytes (74.6 MB), 308 files (166.7 MB uncompressed) |

Content validation passed for the folder and the ZIP; `RealReleaseZip` plus the guards: 32 passed. The file names are the same 308 as in the 43D3 package: no user data, backup, credential, key, Claude file or test program. Unsigned, local-only, not a release. The public version stays `0.1.0-rc.16`.

All 15,097 earlier artifact files, including the six from 43D2B1 and 43D3 named in the brief, have the same SHA-256 before and after this phase.

**Checklist.** Disposable Windows account, made-up names. It checks that the app is unchanged.

1. About shows `0.1.0-rc.17-LOCALTEST.phase43d3a`.
2. Names entered, changed and cleared in Day and Week are right after a restart.
3. Overview, roster, locations and operating rules work as before.
4. Admissions One still refuses a Team Lead, and the entry is back after a restart.
5. Copy Picture and Morning Message, with its placement picture, look as before.
6. Settings → Personal Sync looks as before, with **no** Placement option.
7. The sync folder has no `admissions-placement` folder; local app data has no `placement-sync-state` or `placement-backups` folder.
8. No message about a restore appears.
9. The app starts and closes normally.

## 16. Windows acceptance plan

**Nothing is accepted yet.** Seven validations are open:

| # | Validation | Program or package | State |
|---|---|---|---|
| 1 | 43D2B1 engine, x64 and Arm64 | `RC17-Phase43D2B1` check, 10 checks | Not run |
| 2 | 43D2B1 ordinary app | `RC17-Phase43D2B1-LOCALTEST`, 12 items | Not reported |
| 3 | 43D3 workflow | `RC17-Phase43D3` preview, 21 steps | Not run |
| 4 | 43D3 ordinary app | `RC17-Phase43D3-LOCALTEST`, 8 items | Not run |
| 5 | 43D3A engine, x64 and Arm64 | §14, 14 checks | Not run |
| 6 | 43D3A workflow | §14, steps below | Not run |
| 7 | 43D3A ordinary app | §15 | Not run |

> **Owner decision 2026-12-20 (Phase 43D4 brief): approved.** Validations 1–4: *Superseded by owner-approved Phase 43D3A acceptance coverage; not independently passed.* Validations 5–7 stay pending. The owner also confirmed §1.5 (compatible decisions combine; genuinely contradictory ones need review) and §1.4 (one row in use, histories kept).

> **Owner decision 2026-12-20 (Phase 43D4A brief).** Validation 7 (ordinary app, §15): *superseded by the corrected Phase 43D4A package; not passed.* Its nine checks are Gate C of the [Phase 43D4A checklist](phase43d4a-placement-sync-integration-safety-corrections.md#23-windows-acceptance-one-checklist). Validations 5 and 6 stayed required with the programs of §14 (Gates A1, A2 and B there).
>
> **Owner decision 2026-12-21.** Validations 5 and 6 with the programs of §14 are *superseded, not passed*: the Phase 43D4A programs contain the same checks and scenarios. Use the [Windows procedure](windows-acceptance-phase43d4a.md).

**Proposal, as written before that decision.** Run 5, 6 and 7 only, and let them replace 1–4. Reasons: check 5 contains the ten 43D2B1 checks unchanged and uses the present code; the replace step changed slightly (§10), so 1 would test older code; 3 asks for answers that no longer exist. Until this is approved, 1–4 stay open. The original 43D2B failure (8 of 9 checks, twice, replacing a published file while it was read) stays on record: checks 2, 3 and 10 of the new program are the ones that answer it.

OneDrive itself is tested in 43E, not here.

**Workflow steps** (x64 preview program; the Arm64 one is optional). Please note the number of any step that differs.

| # | Do | Expect |
|---|---|---|
| 1 | Scenario 3, **Review conflicts** | Five conflicts in plain words; nothing selected; the button stays grey until you choose |
| 2 | **Back to summary**, **Cancel**, **Show all data** | Nothing changed on either computer |
| 3 | Scenario 3, **Other computer changes**, **Confirm and synchronize** | Refused with a reason and a new comparison |
| 4 | Scenario 9, Synthetic Kiosk, **Review…** | Both locations with their dates; "After combining"; three entries differ; neither answer selected |
| 5 | Choose "different places", confirm | Both stay; nothing else changed |
| 6 | Scenario 10, **Review…**, choose "one place", confirm | One Synthetic Kiosk; the differences are now conflicts to review |
| 7 | **Exchange with others** twice, **Show all data** | One Synthetic Kiosk on both, with the dates of both |
| 8 | **Backups…**, restore the newest, confirm the comparison again | The question says other computers aren't undone; the two are combined again |
| 9 | Scenario 10, open **Review…**, then **This computer changes** and confirm | Combined, as that change isn't about the Kiosk |
| 10 | Scenario 5, **Review conflicts**, Synthetic Morgan | Rename or make inactive for each record; there is no "one person"; the name field comes into view |
| 11 | Scenario 12 | Says it may be a copy and the original can't be checked; must be confirmed |
| 12 | Scenario 5, **Switch folder** | Says it is a different folder and asks for a comparison |
| 13 | Scenario 5, **Hide sync folder**, **Close and reopen** | Says it isn't available, not that it is empty |
| 14 | Scenario 8, **Backups…** | The damaged one says "Damaged — cannot be restored." and its button is grey |
| 15 | Scenario 7, **Open Placement** | No names; says a restore isn't finished |
| 16 | There, **Finish restoring** | Placement opens with the restored names |
| 17 | Scenario 6, **Finish synchronizing** | Combined |
| 18 | Scenario 3, **Block backups**, **Confirm and synchronize** | The backup couldn't be made; nothing combined |
| 19 | Scenario 11, **Review conflicts** | Long names wrap; all buttons are visible, also after **Small / Large** |
| 20 | **Light / Dark** on a few screens; a review with only the keyboard | Readable; everything can be reached; the focus is visible |

## 17. Limitations

- Nothing in this phase has run on Windows or used OneDrive.
- Combining can't be taken back on every computer.
- Two entries for one employee can be told apart, not joined.
- An earlier development build shows a combined location as two. No released version reads these files.
- Three local files are not replaced in one atomic step; §9 makes a half-done state known and recoverable.
- Several backups of one second differ on screen only by order and purpose.

## 18. Requirements for Phase 43D4

1. Placement Sync can be turned on independently of Personal Sync (§7), and is off by default.
2. Comparison and confirmation before anything is shared.
3. The folder check (§6) before every pass.
4. Status, and **Sync Now**.
5. Scheduling and repeated tries; behaviour at startup.
6. Live refresh of Day, Week and Overview, and of roster, locations and rules.
7. A field being edited is never disturbed.
8. The unfinished restore in the app, including the list of backups when the note can't be read (§9).
9. The picture and Morning Message match what is shown after a received change.
10. A quiet notice of open conflicts.
11. Publishing for at most two seconds when closing.
12. Turning Personal Sync off doesn't turn Placement off; turning Placement off deletes nothing.

43D4 needs its own authorization. *(Authorized 2026-12-20 and implemented locally: each of items 1–12 is answered in [Phase 43D4](phase43d4-placement-sync-production-integration.md) §5–§21; awaiting owner validation. This 43D3A record's own Windows validation stays pending and is not replaced by 43D4 artifacts.)* The repair of existing Personal Sync (43S1–43S3) is separate and still blocks the publication of RC.17.

**Product specification:** Updated

§24A.9: the five decisions, as requirements for the unavailable feature. The app's released behaviour is unchanged.

**Architecture documentation:** Updated

`docs/architecture.md`, `docs/architecture/personal-sync.md`, `docs/architecture/data-and-persistence.md`, `docs/architecture/testing-and-performance.md`, and the Phase 43C, 43D2B and 43D3 records. One registration was added (`IPlacementRestoreRecovery`). No dependency, database schema, published format version or Placement file format changed.
