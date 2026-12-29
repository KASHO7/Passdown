# Phase 43D4 — Placement Sync production integration

Status: **implemented locally, awaiting owner validation.** Targets RC.17. Branch `feature/placement-insights`, starting HEAD `19806048e2631538891082c682b72d3c54ffd16f`. Placement Sync is **off by default**. Not accepted on Windows; never used with a real OneDrive; nothing pushed, merged, tagged, signed or published. RC.16 is unchanged.

> **Corrected by [Phase 43D4A](phase43d4a-placement-sync-integration-safety-corrections.md) (owner decisions of 2026-12-20).** The safety review found defects in turning off during a pass, closing for an update, a failed setting save, the waiting screen, the Morning Message notice, Admissions One eligibility and recovery without a usable backup. Where the two records differ, 43D4A applies. The package of §31 is superseded and not to be used for acceptance; it was not passed. The current Windows checklist is the [Windows procedure](windows-acceptance-phase43d4a.md) (confirmed 2026-12-21), and the 43E plan is 43D4A §24.

## 1. Owner decisions (2026-12-20, Phase 43D4 brief; recorded before the code)

| # | Decision |
|---|---|
| 1 | The Phase 43D3A Windows runs replace the earlier ones of 43D2B1 and 43D3 |
| 2 | Compatible decisions that locations are one place combine transitively; genuinely contradictory ones need review |
| 3 | A combined location is one row in use; the original histories are kept |
| 4 | Phase 43D4 may be developed while Windows acceptance is pending |

All earlier safety requirements stay in force. This is not a Windows acceptance, not an OneDrive acceptance and not a permission to release. No push, merge, tag or publication.

## 2. Windows gates

| Earlier gate | State |
|---|---|
| 43D2B1 engine (x64, Arm64), 43D2B1 ordinary app, 43D3 workflow, 43D3 ordinary app | Superseded by owner-approved Phase 43D3A acceptance coverage; not independently passed. |

| Replacement gate (43D3A artifacts) | State |
|---|---|
| A. Engine check x64, 14 of 14 | Pending |
| A. Engine check Arm64, 14 of 14 | Pending |
| B. Synchronization preview, 20 steps | Pending |
| C. Ordinary application, 9 checks | Pending; since 43D4A with its package |
| D. Phase 43D4 integration (§28) | Pending; since 43D4A with its package and its §23 |

The two failed Windows runs of Phase 43D2B (8 of 9 checks, twice: replacing a published file while a cooperative reader had it open) stay on record in [Phase 43D2B1](phase43d2b1-windows-publication-compatibility.md). Checks 2, 3 and 10 of the replacement engine check answer them. Phase 43D4 artifacts don't replace gates A–C without another owner decision; §28 proposes how one Windows session can cover A–D.

## 3. Combined locations: transitive, never chosen (decisions 2 and 3)

A decision that two locations are one place is the setup field `place/<higher id>/same-as` = lower id (Phase 43D3A, format 1, unchanged). `PlacementSyncPlaces` groups every such decision with union–find; the lowest id of a group is canonical, whatever order the decisions and files arrive in. So "first = second" on one computer and "second = third" on another make one location of all three everywhere, also though nobody combined the first and third. Every original id, its assignments, clears, manual closures and rule history stay in the records and the folder under that original; a late file joins the same location; values that differ become one conflict with every candidate and nothing is chosen. A computer that had several of the originals as rows gets one local row, after a backup.

**Contradictory decisions.** "They are different places: keep them separate" is not recorded anywhere: separate is only the state while nobody has combined them. So with the current format two identity decisions can't contradict each other, and none is overridden. What can disagree are values (two names for one field), and those stay open conflicts. A durable "these are different" would need a new setup field, which §58 of the brief reserves for approval; it was not added. If one is wanted later, it needs an owner decision on what wins when someone else combines the same pair.

Regression tests: `PlacementLocationConsolidationTests.Compatible_decisions_combine_through_each_other` (three computers, two decisions, one row, every original kept, nothing asked again) and `Combined_through_each_other_different_values_are_one_conflict_and_nothing_is_chosen`; the earlier `Decisions_made_without_knowing_each_other_all_hold_and_nothing_is_chosen` and the twelve random orders stay.

## 4. One row in use

Combining replaces the originals' local rows with one row, so Day, Week, Overview, roster assignment summaries, the Placement picture and the Morning Message picture read one location from the local files; nothing counts it twice and no employee text is rewritten. Shown in `P43D4-PlaceCombined` (§24). Placement Insights is not started.

## 5. Settings: its own choice, off by default

`IPlacementSyncSettingsStore` (Application) / `FilePlacementSyncSettingsStore` (Infrastructure) keep `placement-sync.json` in local app data: `{ "IsEnabled": bool, "Folder": string }`, written atomically. It is not part of Personal Sync's `sync-config.json`, is never synchronized or packaged, and holds no credentials.

- No file, or a file that can't be read completely (not JSON, no `IsEnabled`, wrong type), is **off**. An unreadable file is left as it is and Settings says the choice couldn't be read; it is never turned on again by itself.
- An RC.16 upgrader has no file, so it is off. Nothing else is taken as consent: not a Personal Sync folder or its manifest, not Placement data, not other computers' Placement files in the folder, not an earlier association in `placement-sync-state/`.
- The only code that writes "on" is `PlacementSyncCoordinator.TurnOnAsync`, reached from a confirmed comparison (`ConfirmAsync` with a backup, or finishing that confirmed first synchronization) or from switching on again for the folder this computer confirmed (§9). Guarded by `Phase43D4PlacementSyncIntegrationTests.The_app_saves_the_choice_on_only_from_a_confirmed_comparison`.
- Turning off writes `IsEnabled: false` and keeps the folder, local data, pending publication, open conflicts, backups and association. Nothing in the sync folder is removed.

## 6. Settings screen

Settings → **Placement Sync** (its own entry and section beside Personal Sync): one switch, a sentence saying what is shared, the folder with **Choose Folder…**, the status as a badge with one or two sentences, **Sync Now**, **Review conflicts** when there are any, and **Placement backups…**, which opens whether or not Placement Sync is on. Existing panel, badge and button styles; no dashboard, no emoji. A folder in the app's own local data is refused. When Personal Sync uses the same folder, a note says that each keeps its own files there and that turning one on or off doesn't change the other.

The comparison, review and backups (Phase 43D3 / 43D3A screens) open over the window; Escape goes back a step. While one is open no pass starts by itself (`Hold`).

## 7. Destination

The folder is recognized by the manifest's `SyncSpaceId` as in Phase 43D3A; Personal Sync is never started to read or create it. Choosing a folder while Placement Sync is off only selects it ("Not compared yet"). Choosing another folder while it is on opens that folder's comparison; the folder in use stays in use until the new one is confirmed, nothing is published to the new one before, and closing the comparison changes nothing. A copy, a reset, an unverified move, another folder, a new reference or a damaged identity all stop the passes with **Confirmation required**; pending changes and conflicts stay.

## 8. First enablement

Switching on: a folder is picked if there is none → the destination and any unfinished restore are checked → the non-destructive comparison (also for an empty folder) with conflicts and same-named locations → the privacy text (§10), always visible above the buttons → **Confirm and synchronize** → a validated backup → the merge and first pass → only then the choice is saved as on and the schedule starts. Switching on publishes nothing. Cancel, a changed comparison, a failed backup or an unavailable folder leave it off and say so. A confirmation whose first pass was interrupted is on (it was confirmed) and is finished by the next pass, as in Phase 43D3. If the app stops between the confirmation and saving the choice, the next start is off and switching on finds the confirmed folder (§9).

## 9. Turning off and on again

Off: the schedule stops, a running pass is cancelled (a file already being replaced is finished by the system), and nothing runs after. On again: the destination and an unfinished restore are checked again. **The same folder, still confirmed and with its first synchronization finished, goes on without another comparison** (`TryEnableAsync`); what was saved meanwhile is published by the first pass. Any other state opens the comparison.

## 10. Privacy

Before confirming (`ConfirmNote`, visible at 960×640 too): what is shared (placements, the roster, locations, operating rules and colours); the files hold employee names as readable text; the app doesn't encrypt them; anyone who can open the folder can read them; use an approved folder with restricted access; a backup on this computer holds the same data. Settings repeats the short form beside the folder and the backups. It is not asked again for every pass. Diagnostics never hold names (§19).

## 11. Coordinator

`IPlacementSyncCoordinator` / `PlacementSyncCoordinator` (Application, one singleton) is the only way the app synchronizes Placement. One pass at a time for the profile; across copies of the app the engine's pass lock still decides (`Busy` → waiting, tried again). Triggers that come during a pass become one more pass; a change saved during a pass stays waiting after it. No task is started without a cancellation token; nothing is raised after `StopAsync`. Passes run on the thread pool, never on the UI thread. It uses the one Phase 43D3A workflow and engine. Its `Workflow` wraps that workflow so screens and passes take turns, turns synchronization on after a confirmation and off after a restore, and refuses decisions and combining while it is off.

## 12. Schedule

| When | What |
|---|---|
| App start (after the window is shown, in the background) | One pass if on |
| A saved local change | One pass 5 s after the last save |
| Every 5 minutes | One pass |
| Opening Placement | A pass, at most once a minute |
| Sync Now | One pass now, after one that is running |
| Temporary failure (busy, folder unavailable, interrupted, backup or state unreadable) | Again after 15 s, 30 s, 1 min, 2 min, then only with the period |
| Needs the user (another folder, a new reference, many dates, not joined) | Said once; not tried again until the user acts or the period |
| Closing | One bounded last pass if saved changes wait (§17) |

Independent of Personal Sync's schedule; no timing settings for the user.

## 13. What triggers a pass

Only a **committed** change: the screens use the stores through `NotifyingPlacementStore`, `NotifyingPlacementRulesStore` and `NotifyingAdmissionsRosterStore`, which report a save that changed something and had no conflict (opening, closing, Breaker / Float, clears, closures, copy previous date, copy week, import, roster, locations, order and colours, rules, conflict decisions, combining). Typing, a failed save, a refused Admissions One entry, an unresolved local save conflict, temporary UI state and per-computer preferences don't. Synchronization uses the stores directly, so it never triggers itself. A crash between the save and the pass loses nothing: the engine compares the files with its records at the next start.

## 14. Incoming changes

Through the engine as before: version vectors decide, never timestamps; a publication is not taken as received anywhere. The pass returns the fields it wrote; the coordinator raises `Received` with their dates and whether locations, rules or the roster changed. A restore raises it for everything. No network is used.

## 15. Live refresh

`PlacementSyncSettingsViewModel` reads the roster again (when the setup changed) and then, on the UI thread, `MainViewModel` hands the change to Placement and an open Morning Message.

- **Day and Week**: the dates on screen are read again (in turn with saving) and changed fields are shown in their rows; the date, view, filter, selection, scroll and focus stay. When locations, names, colours or order changed, the rows are laid out again only while nothing is being entered; otherwise it waits.
- **Overview**: read again; entries are replaced in place.
- **Roster settings, Edit locations, rules**: the roster screen exchanges only rows that say something else; a row being renamed keeps its text. Edit locations, import and the date-range panel keep what they show and take it in when closed.
- Another section shown: read when Placement is shown again.

## 16. Typing protection

- The field with the keyboard focus, and every field with an unsaved, refused or conflicting entry, is shared with the engine (`PlacementOpenEntries`), so a received value for it waits and is written once the entry is saved or left (the engine's Phase 43D2B "held" values; a pass follows when one is released).
- On screen, `PlacementDayEditor.Follow` never changes those fields; their older starting point stays, so saving later finds a newer value and asks (Phase 43D1). Nothing commits or publishes unfinished text, and no whole date is saved from an old copy.
- The open suggestion list is not rebuilt under the user (`HoldsSuggestions`); suggestions follow the new roster once the field is left. Whether a name may be placed is always checked against the current roster.
- **Defect found and fixed in this phase:** clicking a name in the suggestion list moves the focus into the list. That counted as leaving the field, so a waiting received value was written under the pick and the pick was lost. Now focus in the field's own list doesn't end the entry, and a waiting row layout is taken in only after the entry is saved. Real-window tests `Phase43D4_ReceivedChange_WhileTyping…` and `Phase43D4_ReceivedName_ForTheFieldBeingTyped…`; all Phase 43A autocomplete tests pass unchanged.

## 17. Notices, review, backups, recovery

- **Notice** (`PlacementSyncNoticeViewModel`): one quiet line under the Placement title, e.g. "2 synchronization conflicts need review." with **Review** and **Dismiss**, or "Placement synchronization waits for your confirmation." with **Open**. Never opens anything by itself; hidden while off; dismissing hides the line only and it returns when there are more. Save conflicts keep their own message (Phase 43D1). The page subtitle says whether Placement is shared through the sync folder.
- **Review** from the notice or Settings: the Phase 43D3 / 43D3A review, unchanged: no default winner, no keep-all, no "same person" for the roster.
- **Duplicates**: same-named locations are only offered (Phase 43D3A); nothing is combined in the background.
- **Admissions One**: an unresolved role conflict grants nothing (engine rule, Phase 43D2B); saved assignments stay; eligibility is checked against the current roster when a name is picked or saved.
- **Backups and recovery** open from Settings and from the Placement restore note whether Placement Sync is on or off, Personal Sync is off, the folder is away, setup isn't done or a restore note is damaged. Retention 5 usable + 1 damaged, a backup before a restore, an explicit confirmation; a restore turns Placement Sync off (Personal Sync is not affected) and the next enablement compares again. It isn't a global undo.
- **Unfinished restore**: no pass, comparison or decision; Placement shows no data; Morning Message leaves its picture out; Settings shows **Recovery required**; **Finish restoring** (or, with a damaged note, choose a backup again). An unfinished restore at startup turns the setting off. The note is never deleted or repaired by guessing; if a destructive step were needed, the app would stop and say so (none was needed).

## 18. Status wording

Disabled · Setup required · Ready · Synchronizing · Local synchronization complete · Changes waiting to synchronize · Destination unavailable · Confirmation required · Conflicts need review · Recovery required · Synchronization interrupted · Synchronization failed. With "Local synchronization complete": "This computer and the sync folder on it agree. OneDrive or your cloud service sends the files to your other computers; this app can't see whether that happened." Never "All computers are up to date" or "Uploaded"; guarded by `Every_status_speaks_only_of_this_computer`.

## 19. Diagnostics

Logged: startup state and whether the setting was readable; each pass's trigger, status and counts (received, published, held, conflicts, skipped and blocked files); each blocked file's two Windows error codes and whether the second way was tried; turning on and off and why; a stopped or failed pass with the exception type; the closing limit reached. Never names, assignment text, roster contents, file contents, credentials or the folder path.

## 20. Morning Message

Received placements for the open date refresh the picture; typed text stays. With open conflicts a notice in the screen says "…review in Placement. The placement picture uses the values saved on this computer." It is general (not per date) and never part of what is copied. Formatting is unchanged.

## 21. Startup and closing

**Startup:** the coordinator starts in the background after the window is shown; with the setting off it reads one small file and stops (≈3 ms on the Mac). An unfinished restore turns it off. An unavailable folder is said and tried again; nothing is created.

**Closing:** after the existing flush of unsaved edits, the Placement stop runs beside the other stops. With saved changes waiting (or a pass running) it gets one last pass of at most 2 s: after 1.8 s it is cancelled, and 0.2 s is left for it to notice. A pass the system doesn't return from (a file operation in progress) is left: every file is replaced whole and the next start continues. `App` additionally stops waiting after 2 s whatever happens. Only saved values are published. It doesn't wait for, or block, Personal Sync's stop. Native file operations can't be interrupted; that is the one limit.

## 22. Isolation from Personal Sync

All four combinations tested (`Personal_Sync_and_Placement_Sync_never_switch_each_other`). Placement only writes `admissions-placement/` and, on confirming an empty folder, the folder identity (Phase 43C §13); it never publishes or applies drafts, notes or ERT, never starts Personal Sync's schedule, and the manifest contract is unchanged. The Personal Sync silent-overwrite defect is **not** repaired here; 43S1–43S3 stay a separate RC.17 blocker.

## 23. Tests

New: `Phase43D4CoordinatorTests` (Application; 51 cases: off by default, unreadable choice, setup required, every folder state that needs a comparison, resume without comparing, confirmation, failed confirmations, interrupted first pass, unsaved choice, disable during a pass, another copy turning it off, startup, debounce of 25 saves, change that saved nothing, failed save, coalescing and no overlap, change during a pass, opened at most once a minute, bounded retries, needs-the-user, held entries, holding while a screen is open, unexpected errors, received dates, refused decisions while off, restore turning off, unfinished restore at start, backups without a folder, closing with nothing / saved changes / a running pass / the limit reached with and without cancellation / an unfinished restore); `Phase43D4PlacementSyncIntegrationTests` (Infrastructure; settings file, opt-in source guard, RC.16 upgrader with data and a Personal Sync folder, two computers with debounced publication and typing held, only Placement files written, off and on again without another comparison, another folder, restore turning off across a restart, a restore interrupted before the choice was saved, restart with saved changes, folder unavailable at start); `Phase43D4PlacementLiveRefreshTests` (Day, other date, Week, Overview, focused field, unsaved unfocused entry, received location while typing, another section shown, rapid arrivals); `Phase43D4PlacementSyncSettingsTests` (off by default, switching on and cancelling, confirming and turning off and on, local-data folder refused, new folder while on, backups while off, restore turning off, unfinished and damaged restore notes, unreadable choice, four Personal Sync combinations, notice, status wording); `Phase43D4ReceivedChangesTests` (roster rows in place, rename in progress, cancelled rename, Morning Message picture and notice); five real-window tests (§16 and the damaged restore note, §24); two transitive-consolidation tests (§3).

Changed: `PlacementSyncFailureTests.The_app_neither_registers_nor_uses_the_engine` (Phase 43D3) is replaced by `Only_these_files_of_the_app_use_Placement_synchronization` (every source file outside `Application/Placement/Sync` that names Placement synchronization is listed; the restore recovery still may not compare, confirm, sync, join, combine or decide) together with the stronger opt-in guard above. The three Settings-markup tests of §27 were made exact for the new section. No other test was changed, and none was skipped or weakened.

Totals and guards: §27.

## 24. Screenshots

`artifacts/design-review/phase43d4/` (not committed), Light and Dark, 1280×860 and 960×640, synthetic simulated computers, long names in the Phase 43D3A shots: `P43D4-SetOff`, `-SetOnAlone`, `-SetBothOn`, `-SetFolderChosen`, `-SetRunning`, `-SetWaiting`, `-SetUnavailable`, `-SetConfirm`, `-SetConflicts`, `-SetRecovery`, `-SetInterrupted`, `-SetUnreadable`, `-ScreenCompare`, `-ScreenPrivacy`, `-ScreenReview`, `-ScreenBackups` (one damaged), `-ScreenRestoreAsk`, `-ScreenUnfinished`, `-ScreenDamagedNote`, `-PlaceNotice`, `-PlaceDayIncoming`, `-PlaceWeekIncoming`, `-PlaceCombined`, `-MessageIncoming`. 96 images, each scenario in its own process. Reviewed: every status and the switch fit at 960×640 with the long folder path wrapped; the privacy text stays above the buttons; the restore confirmation names what is and isn't affected; the damaged-backup row can't be restored; Day shows the received name and updated counts; the combined location is one row; the Morning Message notice is under the preview and not in it. Found and fixed: the damaged restore note only offered a small footer link, so it now has **Choose a backup…** in the note (real-window test `Phase43D4_DamagedRestoreNote_OffersChoosingTheBackupInTheNote`); a fixture fault (the stand-in coordinator gave the screens the raw workflow) was fixed in the fixture only. Left as is: the Settings section list highlights the section at the top of the page, so with Placement Sync scrolled into the lower half "Personal Sync" can stay highlighted (existing scroll-spy behaviour, Phase 35F).

## 25. Performance (Mac, Apple silicon, Release; not Windows)

`tools/perf-benchmarks placement-sync-coordinator <scratch> 20`, 200-date season, two computers, real files:

| Step | Median | p95 |
|---|---|---|
| Start with Placement Sync off | 2.7 ms | 3.2 ms |
| Start with it on, through the first pass with nothing new | 72 ms | 89 ms |
| A pass with nothing new (Sync Now) | 77 ms | 84 ms |
| Save one name and publish it | 51 ms | 70 ms |
| Take in one name from the other computer | 123 ms | 132 ms |
| [UI thread] an open Day shows a received name | 24.5 ms | 26.4 ms |
| Closing with one saved change waiting | 31 ms | 34 ms |
| Closing with nothing waiting | < 0.1 ms | < 0.1 ms |

Passes run off the UI thread; only showing a received change touches it. Phase 43D3A figures, re-measured (`placement-sync-workflow`, same fixtures): five seasons with 2,200 conflicts — compare 268 ms (43D3A ≈ 0.27 s), backup + combine + publish 1.06 s (≈ 1.0 s); combining two locations over five seasons 483 ms (≈ 0.5 s). Unchanged.

Placement screens (`placement`, one synthetic year): Day cold activation 40 ms, next date 2.9 ms, first Week 114 ms, next week 7.9 ms, typing a name + save in Week 1.0 ms, returning to Placement 2.9 ms; saving one field 3.0 ms (one date) to 14 ms (1,000 dates). Opening Placement now also asks for one pass at most once a minute; that pass runs off the UI thread. Windows profiling has not been done.

## 26. Artifacts

**Standalone programs:** the engine and workflow changed only in comments in this phase, so the Phase 43D3A engine checks (x64, Arm64) and previews stay the ones for gates A and B; no Phase 43D4 standalone programs were built, and none of the 43D3A ones was replaced.

**LOCALTEST package:** §31.

## 27. Validation (Mac, Apple silicon; not Windows)

| Check | Result |
|---|---|
| Release build of `CarowindsPassdown.slnx` | 0 warnings, 0 errors |
| Domain | 517 passed |
| Application | 1,685 passed |
| Infrastructure (incl. 31 repository guards) | 1,873 passed |
| Documents | 730 passed |
| UI mixed partition | 2,496 passed |
| UI real-window classes, each alone | 35 + 212 + 2 + 7 + 4 + 63 = 323 passed |
| **Total** | **7,624 passed, 0 failed, 0 skipped** (43D3A: 7,519; +105) |
| Repository guards | 31 of 31 |
| Engine check program (macOS) | 14 of 14, three times |

Three existing tests named every Settings entry exactly and failed with the new section: `Phase35FNotesHistorySettingsTests.SettingsMarkup_SectionListPointsAtRealGroups_InPageOrder_AndScrollsOnePage` (the list now has "Placement Sync" after "Personal Sync", still in page order), `…SettingsMarkup_SwitchesBindTheExistingSettings_AndSyncStatusIsNeverAssumed` (still exactly three switches before Placement Sync's section, and exactly one in it, bound to its own view model and never to a Personal Sync setting) and `Phase26PriceHistorySyncUiTests.SettingsMarkup_SaysPersonalSyncIncludesVerifiedOfficialPriceHistory` (still one folder picker before Placement Sync's section; the only other is Placement Sync's own). Each was made exact for the new layout, not looser.

Source baseline reviewed: the implementation commit of this phase on `feature/placement-insights` (parent `0d5642a`); the working tree also holds the untracked Phase 38A audit and the local Claude files, neither part of it.

## 28. Windows acceptance plan (proposal; no gate is waived)

One Windows session on the 43D4 LOCALTEST, in this order. Each earlier check keeps its number and is answered by the artifact named.

| Gate | Artifact | Covers |
|---|---|---|
| A | 43D3A engine check x64 and Arm64 (unchanged, byte-identical) | 14 of 14 each, including the cooperative-reader replacement (checks 2, 3, 10) |
| B | 43D3A preview (unchanged) | 20 steps |
| C | 43D4 LOCALTEST, Placement Sync left off | the 9 ordinary-app checks of 43D3A, plus: Settings shows Placement Sync **Disabled**, nothing is written to the Personal Sync folder |
| D | 43D4 LOCALTEST with a local test folder (not OneDrive) | turn on → comparison and privacy text → cancel (still off) → confirm → status; edit a name, wait ~5 s, see the file in the folder change; Sync Now; turn off and on (no comparison); choose another folder (comparison, old one stays); a second profile or copy receiving a change while a name is being typed and its suggestion list is open; the notice and review; backups while off; a restore turning it off; close the app right after a save |

The engine and workflow of 43D3A did not change in 43D4, so A and B keep their artifacts. A–D replace nothing until the owner accepts them.

## 29. Phase 43E prerequisites (not started)

Actual OneDrive validation needs: gates A–D accepted; two Windows computers with the same personal OneDrive account and a folder the owner approves for readable employee names; synthetic roster and names only; scenarios: both online, one offline then back, both editing one field offline, a copied folder, a moved folder, OneDrive "free up space" on the folder, a paused client, closing during upload. 43S1–43S3 remain a separate blocker for RC.17.

## 30. Limitations

- Explicit "different places" is not remembered (§3).
- The Morning Message conflict notice is general, not per date (43C §9.2 asked for the date's own; deviation recorded). Resolved in Phase 43D4A.
- A received change to the row layout waits while anything is entered or Edit locations / import / range is open; it then shows on leaving, saving or the next pass.
- Cancellation can't interrupt a native file operation; closing then leaves it to the next start.
- No Windows run, no OneDrive run; Mac timings only.

## 31. LOCALTEST package (superseded by Phase 43D4A, not passed)

| | |
|---|---|
| Built from | commit `85e7f97` (clean tree apart from the untracked Phase 38A audit), `Build-PortableRelease.ps1 -LocalTestLabel RC17-Phase43D4-LOCALTEST -LocalTestVersion 0.1.0-rc.17-LOCALTEST.phase43d4` |
| Path | `artifacts/local-test/RC17-Phase43D4-LOCALTEST/LOCAL-ONLY-RC17-Phase43D4-LOCALTEST-win-x64.zip` (not committed) |
| SHA-256 | `315bb0c42eee994db2b8eca3349fa2a8b77ad1fa9723d56ebdeead3ddc09a64f` |
| Files / size | 308 files; ZIP 78,397,859 bytes (74.8 MB), 167 MB extracted |
| Content validation | release validation passed for the staging folder and the ZIP; real-ZIP and repository-guard tests 32 of 32 with this ZIP |
| About identity | `0.1.0-rc.17-LOCALTEST.phase43d4+85e7f97b89267115337ba6b94281aa1602be8d9f`; public source version still `0.1.0-rc.16` |
| Contents | no user data, databases, sync folders, Placement Sync choice, state or backups, credentials, signing keys, Claude files or development tools; Placement Sync is off when it first starts |

Not signed, not published, not a release. Earlier artifacts: all 19,977 files listed before this phase (43D3A engine checks, previews and ZIP among them) still have their recorded SHA-256.

**Product specification:** Updated

**Architecture documentation:** Updated
