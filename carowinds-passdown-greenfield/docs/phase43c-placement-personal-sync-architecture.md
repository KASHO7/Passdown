# Phase 43C — Admissions Placement Personal Sync: architecture and safety plan

Status: **approved by the owner on 2026-12-19 (§18.1).** Synchronization itself is **not implemented**. The first phase, local safe
saving, is recorded in [Phase 43D1](phase43d1-placement-safe-saving.md) (accepted on Windows 2026-12-19) and [Phase 43D2A](phase43d2a-placement-storage-safety.md) (§18.4). The text below is the proposal as approved. Targets RC.17. Branch `feature/placement-insights`; reviewed source baseline `3f95a78`.

## 1. Executive summary

**Goal.** Work on the same Placement assignments, roster and locations from any of the owner's computers.

**Recommendation.** Add Placement as its own optional part of Personal Sync, using the existing sync folder and schedule but not
the existing record format:

- Each computer writes **only its own files**. No two computers ever write the same file.
- Placement is compared **field by field** (one location's Open name on one date is one field). Different fields merge by
  themselves. The same field changed two ways is **never decided silently**: the owner chooses.
- Every field remembers which earlier edits it has already seen. Clocks are not used. Clearing a name is an edit like any other,
  so a cleared name does not come back.
- The first sync on a computer shows a summary, makes a backup and waits for confirmation.
- Existing Placement, roster and rules files keep their version 1 format. There is no database change.

**Three findings shape this design.**

1. **The existing draft sync method must not be copied.** When two computers both publish the same record before seeing each
   other, one edit can be lost with no conflict shown. This was reproduced with synthetic data (§3.4). It also affects Passdown
   drafts today, which needs a separate owner decision (D9).
2. **Placement saves whole days, whole rosters and whole rule files from what is on screen.** With sync, that would undo another
   computer's change. Saving must first be narrowed to what the user actually changed (§4.4).
3. **Closing the app does not sync.** Edits made just before closing are published only at the next start, which defeats
   switching computers. A short publish at close is proposed (D7).

Nine owner decisions are in §18. Implementation is proposed as four phases plus Windows acceptance (§17).

## 2. Owner requirements

From the Phase 43C brief: continue with the same assignments, roster and relevant configuration after switching computers; never
silently erase local history; never choose one computer as authoritative without confirmation; no silent last-write-wins; no
guessing of identities and no rewriting of historical names; Placement stays usable when sync is unavailable; explicit opt-in;
no new services, accounts or telemetry; Phase 43A and Phase 40D behaviour preserved.

Phase 43B2 was accepted by the owner on Windows on 2026-12-19, overall ("it works"); no individual checklist item is claimed.
Latest deterministic total: 7,062 passed, 31 repository guards, clean Release build
([Phase 43B record](phase43b-morning-message-typography.md) §17.5). No production code changed in 43C, so the full suite was not rerun.

## 3. Current Personal Sync architecture

Verified in source. Historical design: [personal-sync-architecture.md](personal-sync-architecture.md).

### 3.1 Summary

| Topic | Current behaviour |
|---|---|
| Transport | Plain files in a folder the user picks (normally OneDrive). The app makes no network calls for sync; the cloud client moves the files. |
| Layout | `Carowinds Operations Sync/` with `manifest.json`, `drafts/`, `notes/`, `history/`, `monthly-ert/`, `ert-date-overrides/`, `official-price-history/` |
| Computer identity | Random GUID in local `device-id.txt`. No user or machine name. |
| Configuration | Local `sync-config.json`: on/off, folder, last folder identity. Off by default. |
| Types | Draft, Operational Note, Finalized Passdown, Monthly ERT, ERT date override (all in a `SyncEnvelope`); official price history (own format) |
| Versions | Envelope 1, manifest 1; draft 4, snapshot 2; note, ERT and finalized payloads 1 |
| Change tracking | SQLite `sync_entity_state`: local revision, last shared content hash, last remote revision |
| Conflicts | SQLite `sync_conflicts`; Keep This Device / Use Other Device. Never by clock. |
| Deletion | Explicit tombstone, kept indefinitely. A missing file is never a deletion. |
| Triggers | Startup, 5 s after a local change, finalization, every 5 minutes, Sync Now |
| File watching | None, by design |
| Retry | 15 s, 30 s, 1, 2, 5 min for folder or file errors |
| Writes | Temporary file, flush to disk, rename. Stale temporary files are cleaned only in known folders. |
| Unsupported or damaged files | Skipped, counted, left in place. 16 MB limit per JSON file. |
| Encryption | None by the app. Files are readable text. |

### 3.2 From a local edit to the other computer

1. The edit is saved locally, then marked as changed.
2. After 5 quiet seconds a pass runs: **import** everything in the folder, then **export** changed records.
3. The cloud client uploads the file and downloads it on the other computer (outside the app's control or knowledge).
4. The other computer finds it at its next pass, within 5 minutes, or at once with Sync Now or a restart.
5. An unchanged open editor reloads; an editor with unsaved typing is protected by a conditional save.

"Up to date" therefore means "matches this computer's copy of the folder", not "uploaded".

### 3.3 Reusable parts

Folder choice and validation, folder identity, process lock, schedule, retry, atomic writer, bounded reader, temporary-file
cleaner, status text, change notification. `official-price-history/` already shows the safe pattern: one file per computer,
written only by that computer, readable even as a renamed conflict copy, and isolated from other types.

The retired Phase 30 Morning Message sync ([record](phase30-optional-morning-message-sync.md)) used per-field versions and
one file per computer, with deterministic multi-computer tests. It was retired with the Builder because of Teams formatting, not
because of sync. Its **ideas** are reused here. Its code, settings and folder stay retired.

### 3.4 Limitation found: a silent lost edit in shared-file records

Draft, note and ERT records are one file written by every computer. A scratch probe (outside the repository, real
`PersonalSyncService`, synthetic drafts) modelled two offline computers:

| Case | Result on computer B, whose own edit was 222 |
|---|---|
| A published; B edited but had not published | Conflict recorded. B keeps 222. Correct. |
| **Both published to their own copy of the folder; the cloud client then keeps A's file and renames B's** | **B's draft becomes 111. Conflicts: 0.** B's edit survives only in the renamed copy, which the app ignores. |

Cause: after publishing, B records its content as shared. When A's file appears under the same name, B looks unchanged since the
last share, so the import is judged safe. The file does not say which earlier version it was based on.

The renaming step is modelled on how cloud clients commonly handle two uploads; it was not observed on the owner's OneDrive. The
window is two computers publishing the same record before the cloud client exchanges them, for example while one is offline.

Consequence for 43C: Placement must not use this pattern. Existing behaviour was not changed (D9).

### 3.5 Can it carry another independent type?

Yes, as a separate channel like price history. **Not** as a new `SyncEntityType`: RC.16 reads that column with `Enum.Parse`, so a
row of an unknown type in the shared local database would make RC.16 throw when listing conflicts after a rollback.

## 4. Current Placement storage architecture

### 4.1 Files

All under the local application-data folder (`%LOCALAPPDATA%\Carowinds Passdown`). None is in SQLite or the sync folder.

| File | Version | Holds |
|---|---|---|
| `admissions-placement.json` | 1 | Every date's assignments; location list |
| `admissions-placement-rules.json` | 1 | Operating rules with history, colours, date exceptions |
| `admissions-roster.json` | 1 | Roster members |
| `placement-display.json` | none | Preview and roster panel visible (this computer) |

### 4.2 Data inventory

| Data | Identity | Saved | Cleared or deleted vs never existed |
|---|---|---|---|
| Daily and historical assignments (same store, no expiry) | Date + location id | 500 ms after typing, and on leaving, switching or closing | **Not distinguishable.** An empty row or date is removed. |
| Opening, Closing | Field of the assignment, **text only** | Same | Not distinguishable |
| Breaker / Float | Date + slot (AM 1, AM 2, PM 1, PM 2) | Same | Not distinguishable |
| Closed for this date | `IsClosed` on the assignment | Same | Not distinguishable |
| Open for this date, date ranges | Exception in the rules file, id `x1`, `x2`… | On the action | Removed entry leaves no trace |
| Roster member | Random GUID id | On each change | Never deleted, only deactivated |
| Role, active | Fields of the member | Same | Not applicable |
| Location | Built-in id (`guest-services`) or `custom-1`, `custom-2`… | Edit locations → Save | Never deleted, only hidden |
| Location order | Position in the list | Same | Not applicable |
| Operating rules | Location id + effective-from date | Same | Later versions are replaced |
| Colours | Location id | Written automatically the first time | Not applicable |
| Name suggestions | None; counted from saved placements | Never stored | Follows the history |

Validation and migration: unreadable files are never overwritten. The roster and rules stores also refuse newer versions; **the
placement store does not check the version number**. No Placement file has ever needed a migration.

### 4.3 Identity findings

- **Assignments store names as text, never a roster id.** A field may hold several people ("A/B").
- **Roster ids cannot collide**, but two computers that each added the same person have two different ids for one name. The roster
  requires unique names and its loader keeps only the first, so a simple file merge would silently drop a member.
- **Custom location ids do collide.** Both computers call their first custom location `custom-1`, even if they are different
  places. Merging by id would put names in the wrong location.
- **Exception ids collide** the same way. Nothing refers to them, so they can be renumbered safely.

### 4.4 Hazards that must be fixed before any sync

| # | Hazard | Needed change |
|---|---|---|
| H1 | Saving writes the **whole day** from the rows on screen, so a stale screen would overwrite a change just received, and it would look like a deliberate edit | Save only the fields the user changed |
| H2 | The roster, locations and rules are saved whole from memory | Same: apply the one change to the current stored version |
| H3 | Loading a day returns an empty day when the file is **unreadable**. Sync would read that as "everything was cleared" | Sync uses a strict read that reports missing or unreadable; it then stops |
| H4 | A day is saved from the rows shown. Names at a location this computer does not know would be dropped | Covered by H1; locations are also applied before dates |
| H5 | RC.16 rewrites these files from its own types and drops fields it does not know | Sync information goes in separate files, never in these |
| H6 | `sync-config.json` is rewritten the same way | The Placement opt-in goes in its own file |

## 5. Synchronization scope

### 5.1 Recommended

| Synchronized | Kept on each computer |
|---|---|
| All dates: Opening, Closing, Breaker / Float, Closed for this date | Selected date, view, filters, search text |
| Date exceptions (Open for this date, date ranges) | Preview and roster panel visibility; appearance; window preferences |
| Roster: name, role, active and inactive | Generated pictures; Morning Message text |
| Locations: name, hidden, order, colour | Folder path, computer id, opt-in, sync state, backups |
| Operating rules with their history | Weather cache, official data, all other settings |

Every historical date is included: there is no expiry today, and Overview search and suggestions depend on history.

### 5.2 Why these belong together

- Assignments point to locations. Without custom locations, names would have no row.
- "Closed for this date" is stored with the day, but "Open for this date" is stored with the rules. Syncing one without the other
  would show different statuses.
- The Admissions One rule depends on the roster. With different rosters, one computer would flag what the other allows.
- Inactive members are needed, or a deactivated person would be offered again elsewhere.
- Order and colour appear in the picture sent to Teams.

Order of applying: locations, rules, roster, then dates. A received assignment is stored even if this computer's roster would not
allow it as a new entry; it is shown like any earlier saved entry (specification §24A.14, R6).

**Remaining difference:** park hours come from each computer's own official data and Passdown draft, so a location's *automatic*
status can differ until both have the same hours.

Future employee aliases: §10.

## 6. Architecture alternatives

| | A. Whole files | B. One record per date | C. Change log | **D. Hybrid: per-computer files, field versions** |
|---|---|---|---|---|
| Idea | Share the three files as they are | One shared record per date, plus roster and settings | Every edit is an event that is replayed | Each computer publishes its full current state; each field carries its version |
| Complexity | Low | Medium | High | Medium |
| Data integrity | Poor: one date's edit replaces every date | Medium: the whole date is at risk | Good if every event arrives | Good |
| Conflicts | Constant | Opening vs Closing on one date conflict | Few | Only the same field, or Closed vs names |
| Cleared names | Can return | Needs tombstones | Explicit | Explicit: cleared is a version |
| Offline, late, duplicate or reordered files | Unsafe | Unsafe in one shared file (§3.4) | Needs ordering and gap handling | Safe; order and repeats do not matter |
| Storage | Smallest | Small | Grows forever, or needs compaction | Larger than the text, bounded |
| Recovery | Whole-file restore | Per date | Replay | Any one computer's files hold everything |
| Testing | Easy, but tests would show loss | Moderate | Large number of cases | One small pure rule; easy to test exhaustively |
| Future Insights | Weak | Adequate | Richest | Good: stable per-field data on every computer |

**A** is rejected: two edits on different dates would conflict or be lost. **B** forces owner review for edits that do not
overlap. **C** adds event ordering and compaction, and its audit history was not requested and would add employee data.

## 7. Recommended design

**D** is the simplest design that meets the requirements.

### 7.1 Files

```
Carowinds Operations Sync/                 (existing; manifest unchanged)
  admissions-placement/                    (new; older builds never look here)
    <computer-id>/                         written only by that computer
      setup.json                           locations, order, colours, rules, exceptions, roster
      2026-10.json                         that month's dates
```

- Independent format: `"Format": "carowinds-admissions-placement"`, `"FormatVersion": 1`. Not a `SyncEnvelope`.
- Each computer publishes everything it knows, including what it received, so the data survives losing any one computer.
- One file per month: fewer files for the cloud client than one per date, and an edit rewrites one month, not the history.

Illustration (synthetic names):

```json
{ "Format": "carowinds-admissions-placement", "FormatVersion": 1, "Computer": "<A>",
  "Dates": { "2026-10-17": {
    "guest-services/open":  { "Value": "Synthetic Patel", "Seen": { "<A>": 4 } },
    "guest-services/close": { "Value": "",                "Seen": { "<A>": 4, "<B>": 2 } } } } }
```

### 7.2 Versions

`Seen` lists, for each computer, the number of its latest edit that this value takes into account (a version vector). Comparing
two versions of one field gives exactly one answer:

| Comparison | Action |
|---|---|
| Theirs includes everything in ours | Use theirs |
| Ours includes everything in theirs | Ignore theirs (an old or repeated file) |
| Neither includes the other, same value | Agree; combine the versions |
| Neither includes the other, different values | **Conflict**: keep ours on screen, keep theirs too, ask |

Revision identifiers are therefore needed. A stored common ancestor is not: the version itself shows whether one edit was made with
knowledge of the other, and this stays true with three or more computers. Tombstones are not separate objects: a cleared field
stays as an empty value with its version.

### 7.3 Recognizing local edits

Each computer keeps a local copy of its last known field values and versions, `placement-sync-state/`, outside the sync folder. At
each pass, any field whose local value differs from that copy is a local edit and gets this computer's next number. No extra
bookkeeping is added to the editor, and typing, Copy week, import, edits made while sync was off, and edits made by RC.16 after a
rollback are all recognized.

Order of one pass:

1. Read the local files strictly. Stop if one is missing or unreadable when it should not be.
2. Number local edits, using only versions this computer had already shown the user.
3. Read the other computers' files; merge; collect conflicts.
4. Write changed fields to the local files, then the local state.
5. Publish this computer's changed files last.

A stop at any step is repaired by the next pass: an applied but unrecorded value equals the incoming one, so it simply agrees.

**A received version counts as "seen" only once it was applied or shown as a conflict.** This is what prevents a late file from
winning or losing silently while the user is typing.

### 7.4 Placing it in the code

| Layer | Addition |
|---|---|
| Application | Pure merge rule, field model, format and validation, contracts |
| Infrastructure | Placement channel (called last by `PersonalSyncService`, as price history is), state and backup stores, strict reads, narrow saves |
| Desktop | Opt-in, first-sync summary, conflict review, status line, live refresh |

Placement failures are isolated: they cannot block drafts, notes, ERT, history or prices. No new package or project.

### 7.5 Identity at the boundary

- Built-in locations keep their ids.
- **New** custom locations and exceptions get globally unique ids. The id is already free text, so the file format does not change.
- **Existing** `custom-N` locations get a shared id that only the sync layer uses, with a local table (`custom-1` ↔ shared id).
  Saved dates are not rewritten.
- If two computers have different people or places under one name, or one place under two ids, the first-sync review asks (§8).

## 8. Initial synchronization strategy

### 8.1 Flow

1. The owner turns on **Sync Admissions Placement**. Nothing is read or written yet.
2. The app compares this computer with the folder and shows a summary.
3. The owner resolves differences, or chooses **Decide later** for any of them; those stay as normal conflicts.
4. On **Start syncing**, the app writes a local backup, applies the result, then publishes. **Cancel** changes nothing.
5. A completion message gives exact counts and the backup date.

No computer is treated as the master. Choosing one side for many dates is available, but always the owner's explicit choice, and the
backup is taken first.

### 8.2 The nine cases

> Cases 6 and 7 were replaced by the owner's decisions of 2026-12-20 ([Phase 43D3A](phase43d3a-placement-architecture-conformance-corrections.md) §3): same-named people both stay and are told apart by a new name; same-named locations stay separate unless the owner combines them after a preview.

| # | Case | Result |
|---|---|---|
| 1 | A has records, B empty | B shows "Add 214 dates, 38 people…" and receives them on confirmation |
| 2 | B has records, A empty | Same in reverse; the order of enabling does not matter |
| 3 | Different dates | Both sets are kept |
| 4 | Same dates, same assignments | Agree; nothing to review |
| 5 | Same date, different assignments | Equal fields agree; a name on one side only is added and counted; different names go to review |
| 6 | Same person added on both | Same normalized name is proposed as one person and listed. The owner can say they are two people, and then gives one a distinguishing name |
| 7 | Different locations or rules | New places are added; a same-named place is proposed as one; `custom-1` meaning two places becomes two; different rules go to review |
| 8 | Inactive member missing elsewhere | Added as inactive. Active on one side and inactive on the other goes to review |
| 9 | Partial names from the 43A defect | Kept exactly as saved. Partial on one side, complete on the other is a difference to review; nothing is completed automatically |

**A blank at first sync.** Older files cannot say whether a blank was cleared or never filled. A name on the other computer is
therefore added, and the summary says how many were added to dates that already existed here. Once syncing, a cleared name is known
to be cleared.

### 8.3 Backup

Copies of the three local files in `placement-backups/<date-time>/` in local app data, before the first sync, before joining a
different folder and before a bulk choice. Never synchronized. Proposed: keep the latest five and offer **Restore**, which stops
Placement sync first. If the backup cannot be written, syncing does not start.
(Owner decision 2026-12-20: the five newest *usable* ones, and the newest damaged one.)

## 9. Conflict resolution policy

### 9.1 Policy

| Situation | Result |
|---|---|
| Different dates | Merge |
| Different locations, same date | Merge |
| Opening and Closing edited separately | Merge |
| Different Breaker / Float slots | Merge |
| Same field, same value | Agree |
| **Same field, different values** | **Review** |
| **Cleared on one, changed on the other, independently** | **Review** ("Cleared" vs the name) |
| Cleared after seeing the name | Stays cleared; older files cannot bring it back |
| **Closed on one, names changed on the other, independently** | **Review**, although they are different fields, because together they contradict |
| Member renamed, other fields changed elsewhere | Merge. Saved placements keep the old text, as today |
| **Same member renamed two ways, or two roles** | **Review** |
| Member deactivated; used in a placement elsewhere | Both kept. The existing quiet "Inactive" note shows |
| **Member deactivated on one and reactivated or re-added on the other** | **Review** |
| Two members who end up with the same name | **Review**: both are kept, one is renamed (2026-12-20; "one person" waits for Placement Insights) |
| Custom location renamed on one | Merge; renamed two ways is reviewed |
| Location hidden on one, staffed on the other | Merge: saved names keep it visible on that date, as today |
| Rules changed for different locations | Merge |
| **Rules changed for the same location** | **Review**, whole rule, never mixed |
| Overlapping date ranges from two computers | Both kept; the existing precedence applies and both are listed |
| Order or colour changed on both | Chosen automatically, the same way on every computer, by version and computer id, not by time. Appearance only (D4) |
| Many offline edits | Only the latest value of each field matters |
| Old file arriving late, repeated or out of order | Ignored, because its version is already included |
| Clocks that disagree | No effect. Times are shown for information only |

The duplicate-placement warning still runs after a merge, so the same person ending up in two places on one shift is shown.

### 9.2 While a conflict is open

Each computer keeps its own value on screen, marked, and stays fully usable. The picture and Morning Message use the value shown
on that computer; **Copy Picture** and **Copy Formatted** say so in the status line when the date has an open conflict.
Choosing a value, or typing a new one in the marked field, settles it everywhere. The other computer then shows it as a normal
update. If both computers settle it differently before seeing each other, that is a new conflict, not a silent winner.

With three or more computers, all different values are listed together.

### 9.3 Unusual changes

If one pass would clear or replace a large share of saved fields (proposed: more than 20 dates), it pauses and asks first. This
guards against a damaged or wrongly restored file being treated as intent.

## 10. Employee identity considerations

- **Synchronization does not need employee identity in assignments.** It moves the text of a field. No change to saved assignments
  and no identity migration is required or recommended before sync.
- Roster ids already exist and are stable. The only identity question is two entries for one person. It waits for Placement Insights (owner decision 2026-12-20).
- Saved complete names, typed names, partial names, initials, inactive, renamed and unmatched names are all carried unchanged.
- Not done: expanding initials, similar-name matching, deleting partial names, rewriting history, or assigning an identity from a
  similar name. An exact match on the roster is only a *proposal* the owner sees.
- One side effect: suggestions come from saved history, so a partial name saved on one computer can also be suggested on the other.

**Later, for Placement Insights.** Historical reconciliation ("this text means this person") is a separate question, best stored as a
separate, owner-confirmed alias list (text → roster id) that leaves the original text untouched. It would be one more item
in `setup.json`, with the same merge rule. To leave room for it, a computer must **keep and republish fields it does not
recognize** within format version 1; a change of meaning would use a new format version.

## 11. Privacy and security assessment

| Question | Finding |
|---|---|
| Where | In the folder the owner chose, and in every copy the cloud client keeps, including its version history and recycle bin |
| Who can read it | Anyone with access to that folder, the cloud account, or a Windows account that can read the files |
| Encryption | None by the app. The provider may encrypt storage and transfer; the app does not control or verify this |
| Readable | Yes: plain text with names, roles and assignment history |
| Shared folders | **Real exposure.** If the folder is shared, everyone with access sees the names. The app cannot reliably detect sharing |
| Logs and diagnostics | Placement code logs exception types only. The diagnostic export contains a report and a log excerpt, not these files. New code must log counts only, and tests must check it |
| Release packages | The sync folder name is forbidden in packages. **The local Placement and roster file names are not on that list**; they should be added in 43D1 as extra protection. Packages are built from publish output, so no leak is known |
| Git | Nothing writes these files into the repository. Tests use synthetic names only |
| Backups | Contain names, so they stay local |
| Turning sync off | Local data stays. Files already shared stay until removed. Deleting them cannot remove provider history or copies on other computers |

Recommendations: a separate opt-in per computer, off by default, even where Personal Sync is already on; a notice before enabling
that names, roles and assignment history will be stored as readable files; and **Remove this computer's shared files** when turning
off. No new employee information is collected. Application-level encryption is not proposed: it would need a password or key shared
between computers and is a separate decision.

**For the owner to check:** whether workplace policy allows employee names and assignments in this storage account, especially if it
is a personal one. This document does not answer that.

## 12. Compatibility and migration strategy

Verified values: SQLite schema 18; envelope 1; manifest 1; draft 4; snapshot 2; Placement, roster and rules files 1.

| Question | Answer |
|---|---|
| New independent format | Yes, version 1, in a new folder |
| Envelope, manifest, existing payloads | Unchanged |
| Database migration | None |
| Local Placement, roster and rules formats | Unchanged |
| New ids | Only for new custom locations and exceptions; still plain text |
| New local files | Opt-in, sync state, backups |

**RC.16 sharing the same folder.** A probe of the current sync engine, whose source is unchanged since RC.16, left an unknown folder and its
old file untouched and reported no error. RC.16 therefore keeps syncing what it does today and ignores Placement.

- RC.16 cannot delete, overwrite or misread Placement files. Had they been put in `drafts/`, they would have been left alone but
  counted as damaged on every pass; a separate folder avoids that.
- A computer still on RC.16 neither sends nor receives Placement. **Every computer that should share Placement needs RC.17**;
  there is no need to upgrade all at once.
- Returning from RC.17 to RC.16: local Placement keeps working. After upgrading again, edits made meanwhile are recognized.
- A future format version: files are skipped and left untouched, with "Another computer uses a newer version. Update this one."
- Test packages use the installed profile on that computer. Testing before release must use a **separate test sync folder** and a
  disposable Windows account, never the owner's real folder.

## 13. Proposed user experience

Proposals only. No separate dashboard is needed.

**Settings → Personal Sync**, below the existing controls:

```
[ ] Sync Admissions Placement
    Shares placements, the roster, locations and their rules with your other
    computers through the folder above.
    Names are stored there as readable files. Anyone who can open the folder
    can read them.

    Synced · Last checked 9:42 AM                          [ Sync Now ]
    2 placements need review                               [ Review ]
```

**First sync:**

```
Start syncing Admissions Placement
  Add to this computer      62 dates, 4 people, 1 location
  Add to the other          18 dates
  Already the same         121 dates
  Names added to dates you already have   7 on 5 dates        [ Show ]
  Different                  3 dates, 1 person                 [ Review ]
  A backup is saved on this computer first.
                                        [ Cancel ]  [ Start syncing ]
```

**Conflict**, one row per difference:

```
Saturday, October 17 — Guest Services, Open
   ( ) This computer     Synthetic Patel
   ( ) Other computer    Synthetic Vance
                                        [ Decide later ]  [ Use selected ]
```

**Placement screen:** nothing when all is well. One short line only for a conflict on the visible dates, or when a change is
waiting for an open field. The conflicting field gets a mark with text, not colour alone.

| Situation | Behaviour |
|---|---|
| Normal use | Automatic, with the existing schedule; Placement, roster and location saves must newly request a pass (they do not today), and opening Placement requests one too |
| Sync Now | The existing button includes Placement |
| Status words | `Synced` · `Changes waiting` · `Folder unavailable` · `Needs review` · `Update needed` · last checked time |
| What "Synced" means | Written to and read from this computer's folder. Upload is up to the cloud client; help text says so |
| Offline | Placement works normally; the status shows `Folder unavailable` or `Changes waiting` |
| Turning off | Stops at once; local data stays. Optionally removes this computer's shared files |
| Changing the folder | The folder identity differs, so the first-sync summary and backup run again. Moving the same folder continues normally |

## 14. Performance and storage

### 14.1 Measured

macOS development computer, Release build, synthetic data (11 locations, 4 breakers, all filled), median values. **Not Windows and
not OneDrive**, which will be slower.

| Today's local file | Size | Save one date | Load one date | Name suggestions |
|---|---|---|---|---|
| 1 date | 2 KB | 3.0 ms | 0.1 ms | 0.1 ms |
| 200 dates | 415 KB | 9.0 ms | 4.3 ms | 6.4 ms |
| 1,000 dates | 2.1 MB | 30.1 ms | 12.4 ms | 20.7 ms |

| Candidate shared layout, 26 fields per date, versions for two computers | Size each | Read and parse all |
|---|---|---|
| 200 files, one date each | 3.7 KB | 8.5 ms |
| 2,000 files, one date each | 3.7 KB | 50.6 ms |
| 7 monthly files (about 200 dates) | 110 KB | 1.2 ms |
| 68 monthly files (about 2,000 dates) | 110 KB | 12.7 ms |

### 14.2 Estimated

- About 200 operating dates a season gives roughly 0.75 MB per computer and 1.5 MB for two, in 14 to 24 files. Ten seasons with
  two computers: roughly 15 MB. Short computer references would reduce this.
- An edit rewrites one monthly file of at most about 110 KB, after 5 quiet seconds.
- First sync of one season: well under a second of app work, plus the cloud client's time.

### 14.3 Rules

- The existing save already rewrites the whole local file; sync adds no second rewrite while typing.
- Sync runs in the background, off the UI thread; no disk reads while typing. The roster stays in memory (Phase 40D).
- Received changes refill only affected fields. The Week grid is not rebuilt unless locations changed.
- No file watcher. Opening Placement requests a pass instead. Startup adds one small read in the existing background pass.
- No expiry for synchronized history. A retention limit would be a separate product decision.

## 15. Live refresh, failure and recovery

### 15.1 Live editing

| Place | Rule |
|---|---|
| Day and Week | Changed fields update in place |
| Field being typed in, or with unsaved text | Never touched. The incoming value waits; if the user then changes the field, it becomes a conflict rather than a silent win |
| Open suggestion list | Nothing in that field changes, and the suggestion list is not replaced until it closes |
| Roster panel | Refreshes when the roster changes; a rename or role being edited in Settings is kept |
| Edit locations, import, date range | Incoming setup changes wait until the panel closes |
| Overview and picture preview | Reload for affected dates with the existing delay |
| Morning Message | Already rereads the saved placement before copying. Its preview should also update when the picture changes, so both always match |
| Save finishing while a change arrives | One lock: a save and a merge cannot interleave, and each changes only its own fields |
| Changing date or leaving | Saves first, as today, then loads the merged result |

**Phase 43A.** That defect was triggered by replacing the suggestion list after a mouse pick. Sync will replace lists more often, so the
43A guard is essential and its tests must also run with a roster update arriving from another computer.

**Closing.** Today the sync schedule stops without a final pass, to avoid hanging on a slow folder. Proposed (D7): after the
normal save, publish this computer's Placement changes only, for at most 2 seconds. If it does not finish, the app closes and the
changes go out at the next start. The cloud client must still finish uploading before the computer is turned off.

No restart is ever needed to see received changes.

### 15.2 Failures

| Failure | Behaviour |
|---|---|
| Folder unavailable, cloud interrupted | Nothing changes locally; existing retry; `Folder unavailable` |
| Partial write | Temporary file and rename; readers never see half a file from the app |
| Half-downloaded or damaged file | Skipped and left in place; the last merged state stays; other files continue |
| Conflict copy made by the cloud client | One writer per file makes this unusual. If present, it is read as another version of that computer's file |
| Duplicate, late or old file | Ignored by version |
| Newer format | Skipped, untouched, `Update needed` |
| Disk full | Local save fails as today and keeps entries on screen; publishing is retried; no backup means no first sync |
| Crash during a pass | Safe at every step (§7.3) |
| Two computers writing at once | Different files |
| Local Placement file unreadable | Sync stops for Placement and publishes nothing |
| **Local Placement file missing, but the state has data** | **Not treated as clearing.** Asks: restore from the synced copy or a backup |
| Local state lost | Rebuilt from this computer's shared files; otherwise the first-sync summary runs again |
| Older local backup or copied Windows profile | Detected when this computer's shared files are newer than its own state. It takes a new computer reference and reviews again, so two computers never share one counter |
| Remote file deleted | Never a deletion of data. The owner of the file publishes it again |
| Folder renamed or moved | Unavailable until chosen again; the same folder identity continues |

## 16. Testing strategy

All with synthetic names, temporary folders and no real clock or cloud service.

**Harness.** Each simulated computer has its own local folder, state, clock and app stores. A simulated cloud sits between their
folders and can delay, reorder, repeat, drop, half-deliver and rename files. The existing two-device tests share one folder and so
cannot show the §3.4 fault; this harness can.

| Group | Covers |
|---|---|
| Merge rule (pure) | Every row of §7.2 and §9.1; **any order and repetition gives the same result** (generated sequences, 2 to 4 computers); no value is ever lost without a conflict |
| First sync | The nine cases; cancel changes nothing; backup content; backup failure stops |
| Dates | Different dates; same date, different fields; same field; clearing; clearing vs editing; Closed vs names |
| Offline and delivery | Reconnect; delayed, reordered, repeated; the §3.4 case must produce a conflict |
| Setup | Roster rename, role, inactive, same person twice; `custom-1` collision; rules; order; unknown location |
| Failures | Every row of §15.2, with the existing write-fault points |
| Compatibility | RC.16-equivalent engine beside Placement files in both directions; local files stay readable by version 1 code; newer format untouched |
| Existing sync | All current Personal Sync tests unmodified; with Placement off, folder contents are byte-identical to today |
| Interface | Typing, open list, pending save and closing while changes arrive; all 43A real-window tests, also with a roster update arriving; picture and Morning Message match the stored names |
| Privacy | Marker names never appear in logs, diagnostics or packages |
| Performance | 1,000 dates: typing, navigation and suggestions compared with Phase 40D |

Key tests are checked by deliberately breaking the rule (for example "always take theirs") and confirming they fail.

**Windows, two computers** (43E): two disposable accounts on two computers or virtual machines, a test OneDrive folder, synthetic names.
First sync both ways; edit on A and continue on B; edit, close at once, continue on B; both offline editing different fields, then
the same field; clear a name; rename, deactivate and change a role; a custom location on each; typing while a change arrives; pause
OneDrive; an RC.16 computer in the same folder; turn off and on; existing draft and note sync; picture and Teams.

## 17. Phased implementation plan

The suggested structure is simplified: dates, roster and locations use the same merge rule, and dates need locations and roster
first, so separate sync phases would add work. The channel **cannot be switched on** in any package until 43D3 is complete.

| | 43D1 Safe local foundation | 43D2 Engine and files | 43D3 First sync and conflicts | 43D4 Settings, live refresh, closing |
|---|---|---|---|---|
| Scope | Narrow saves (H1, H2), strict reads (H3), unique new ids, package exclusion list | Field model, merge rule, format, state, channel, simulated cloud | Summary, matching, backup and restore, review logic, unusual-change pause | Opt-in, status, review screens, refresh, closing publish |
| Depends on | Approval of §18 | 43D1 | 43D2 | 43D3 |
| Likely affected | `PlacementModels`, `FilePlacementStore`, rules and roster stores, `PlacementViewModel`, `PlacementDayEditor`, `AdmissionsRosterState`, `release-content-rules.json` | New `Application` and `Infrastructure` Placement sync types; `PersonalSyncService`, `SyncPathService`, `SyncTempFileCleaner`, DI | New services, backup store | `PersonalSyncSettingsView`, Placement, roster, Overview and Morning Message view models, shutdown |
| Required tests | Existing Placement, 43A and 40D; stale screen does not overwrite | Merge, delivery, failures, RC.16, existing sync | Nine cases, backup, identity | Live editing, 43A with remote updates, closing, accessibility, visual |
| Compatibility risk | Low; no visible change intended | Low; off and separate | Medium | Medium; closing and busy screens |
| Migration | None | None | Local id table only; no saved date rewritten | None |
| Acceptance | No behaviour change; suite green; RC.16 reads the files | Any order converges; nothing lost silently; existing folders untouched | Cancel is harmless; every difference is shown | Owner can enable, use, review and turn off; typing is never disturbed |
| Relative effort | Medium | Large | Large | Large |

**43E — Integrated multi-computer Windows acceptance** (medium): full suite, test package, the §16 procedure, documentation.

43D1 is useful even without sync. Each phase ends with tests, documentation and a stop for the owner.

## 18. Owner decisions required

"Approve all" accepts every recommendation.

| # | Decision | Recommendation |
|---|---|---|
| D1 | Design | Per-computer files with field versions (§7) |
| D2 | Scope | Everything in the left column of §5.1, all dates |
| D3 | Storage of names | Allow readable employee names, roles and history in the chosen sync folder, **after confirming it is not shared and workplace policy allows it** |
| D4 | Conflicts | Review for names, Closed vs names, roster and rules; automatic only for order and colour |
| D5 | First sync | Summary, backup, confirmation; names missing on one side are added and counted |
| D6 | Opt-in | Separate, per computer, off by default |
| D7 | Closing | Publish Placement for up to 2 seconds at close (changes the current "no sync at close" rule, for Placement only) |
| D8 | Backups | Keep the latest five, on this computer only |
| D9 | Existing draft, note and ERT lost-edit risk (§3.4) | A separate fix, planned and approved on its own, before or alongside 43D. Until then: let OneDrive finish and avoid editing the same date on two computers while one is offline |

### 18.1 Owner approval (2026-12-19, Phase 43D1 brief)

All nine recommendations are approved, with these explicit decisions:

- The owner confirms that personal OneDrive is permitted for the intended employee information (D3).
- Placement Sync stays a separate opt-in, off by default (D6).
- Closing may take up to two additional seconds to publish pending Placement changes (D7).
- The latest five local synchronization backups are kept (D8).
- The existing Personal Sync lost-edit defect is repaired separately, **before RC.17 is published** (D9).

Each phase still needs its own authorization.

### 18.2 Release blocker: existing Personal Sync repair

The defect in §3.4 (Passdown drafts; notes and Early Ride Time use the same mechanism) is a **release-blocking data-integrity issue for
RC.17**. Proposed workstream: **43S1** repair architecture, **43S2** implementation, **43S3** integrated synchronization validation. 43S1 reproduced the defect in permanent tests, found four related ways to lose an edit and proposes a repair (2026-12-21): [Phase 43S1](phase43s1-personal-sync-repair-architecture.md). 43S2 implemented the repair on 2026-12-21: [Phase 43S2](phase43s2-personal-sync-lost-edit-repair.md). 43S3 validated both synchronizations together (2026-12-21; Windows owner validation accepted the same day, Personal Sync itself not yet used on Windows): [Phase 43S3](phase43s3-integrated-sync-validation.md).

Evidence to keep for 43S1: each of two computers had its own copy of the folder and both published the same draft (111 on A, 222 on
B). When A's file then arrived under the same name, B's draft became 111 with one import and no conflict. With B's change not yet
published, the conflict was detected. The delivery was simulated; **this was not reproduced on the owner's OneDrive.** The probe
was not part of the repository and must be rebuilt as a permanent failing test in 43S1.

Added 2026-12-20 (Phase 43D4 review and 43D4A §22): closing the window waits without a limit for a running Personal Sync pass, and installing an update ends the app without stopping Personal Sync. 43S1 decides the limit and what may be recorded as shared after it; 43S3 tests both ways of ending.

### 18.3 Change to the phase plan

43D1 delivered narrow saves for assignments (H1) and the package exclusions. Narrow saves for roster, locations and rules (H2), strict reads
(H3) and unique new ids move to the start of 43D2.

### 18.4 Phase 43D2 split (2026-12-19, Phase 43D2A brief)

- **43D2A** — narrow saves for roster, locations and rules (H2), strict reads (H3), unique new ids, unsaved entries that survive a restart, and two running copies
  taking turns. Accepted by the owner on Windows 2026-12-19 (20 of 20 items): [Phase 43D2A](phase43d2a-placement-storage-safety.md).
- **43D2B** — the synchronization engine and files (the 43D2 column of §17). Implemented and switched off; **not accepted** (Windows engine check 8 of 9): [Phase 43D2B](phase43d2b-placement-sync-engine.md).
- **43D2B1** — focused Windows compatibility correction of publishing while a file is being read; no architecture change. Awaiting the owner's Windows revalidation: [Phase 43D2B1](phase43d2b1-windows-publication-compatibility.md). On 2026-12-20 the owner authorized developing 43D3 before that run; nothing was accepted by it.
- **43D3** — first comparison, backup, restore and conflict review. Implemented, not reachable in the app; awaiting owner validation: [Phase 43D3](phase43d3-placement-initial-sync-conflict-resolution.md).

- **43D3A** — conformance corrections to 43D3: combining locations without losing their origin, duplicate roster names, folder evidence, backups, interrupted restore. Five owner decisions of 2026-12-20. Implemented, not reachable in the app; awaiting owner review and Windows validation: [Phase 43D3A](phase43d3a-placement-architecture-conformance-corrections.md).

- **43D4** — Placement Sync in the app: its own setting (off by default), destination, confirmation with the privacy text, schedule, live refresh, typing protection, notices, backups and recovery from Settings, bounded closing; compatible location decisions combine transitively (owner decisions of 2026-12-20). Implemented locally, awaiting owner validation; Windows gates A–D and actual OneDrive pending: [Phase 43D4](phase43d4-placement-sync-production-integration.md).

- **43D4A** — safety corrections to 43D4 after its review: turning off is saved at once, updates close through the bounded stop, one Admissions One answer on every computer and checked at the save, the Morning Message notice about its own date (§9.2; the copy status lines weren't changed), recovery without a usable backup only for files proven to be one saved state, leftover temporary files. Five owner decisions of 2026-12-20. Implemented locally, awaiting owner validation: [Phase 43D4A](phase43d4a-placement-sync-integration-safety-corrections.md); the one current Windows checklist is the [Windows procedure](windows-acceptance-phase43d4a.md), and §24 of the record is the 43E plan.

43D4 took its requirements from 43D3A §18.

### 18.5 Roadmap (2026-12-21)

| Step | State |
|---|---|
| 43D1, 43D2A | Accepted on Windows 2026-12-19 |
| 43D2B–43D4A, Placement Sync | Engine checks 16 of 16 on x64 and Arm64; app accepted on Windows 2026-12-21, one computer with a local folder ([results](windows-acceptance-phase43d4a.md)). The "awaiting" and "not accepted" notes in §18.4 are earlier states |
| 43S1–43S3, Personal Sync repair | Implemented; 43S3 accepted on Windows 2026-12-21. The required steps of this release blocker are done; Personal Sync itself hasn't been used on Windows since the repair |
| **43E, actual OneDrive, two computers** | **Next. [Five-check procedure](windows-acceptance-phase43e.md) authorized 2026-12-21; no check run yet; owner can't test at the moment (2026-12-22)** |
| RC.17 release | Not started. Each step needs the owner's go; the release note must say to update all computers together. Recommended after 43E, which is the owner's decision |
| Placement Insights | [Plan](phase44a-placement-insights-plan.md) approved 2026-12-22 with refinements; [screen designs](phase44b-placement-insights-visual-design.md) approved the same day; [People, Locations, Matrix, Gaps and Names to check built](phase44b2-placement-insights-implementation.md) locally (44B2), waiting for the owner's review and Windows. Settling names (44C), synchronizing them (44D, after 43E) and telling Breaker and Float apart (44E) not started. After RC.17, on its own branch `feature/placement-insights-view` |

Helpful facts, not blocking: how many computers, whether the folder is in a personal or work account, and whether either computer
has custom locations.

## 19. Risks and unresolved questions

| Risk | Level | Mitigation |
|---|---|---|
| A stale screen undoes a received change | High without H1 and H2 | 43D1 first |
| Employee names in a shared or unapproved account | High impact, owner-controlled | D3, notice, separate opt-in |
| An unreadable or missing file treated as clearing | High impact | Strict reads, §9.3, §15.2 |
| Cloud delay makes the other computer look out of date | Likely | Honest status wording, closing publish, pass on opening Placement |
| Suggestion lists replaced while a field is in use | Medium | 43A guard and tests with remote updates |
| First-sync review is long if the histories differ a lot | Medium | Grouping by date, choose a side for many, Decide later |
| A name cleared before the first sync returns | Possible | Counted and listed in the summary; cannot be known from old files |
| A fault in the merge rule | High impact | Small pure rule, generated tests, backup |

Unresolved until tested on Windows: OneDrive's actual renaming and timing, files kept online-only, real network folders and
performance. A test sync folder is needed for this.

## 20. Product specification review status

Reviewed: §16, §17, §22.9, §24, §24A.8, §24A.9, §24A.14.

**Product specification:** Reviewed — no changes required. The specification says Placement and the roster are never synchronized, which matches the application today.

If the design is approved, 43D must update: §16.3 (supported information), §16.2 and §16.7 (opt-in, names in the folder), §22.9 and the
Placement acceptance line "is never synchronized", §24A.8, §24A.9 (synchronization out of scope), §24A.14 (R1) and, for D7, the
sync-at-close behaviour. Morning Message text stays unsynchronized and its retired channel stays retired.

## 21. Architecture documentation review status

**Architecture documentation:** Updated — only the Phase 43B2 Windows acceptance status in `docs/architecture.md` and `docs/architecture/desktop-ui.md`. This proposal is not described there as implemented, because it is not.

Reviewed against source: Personal Sync service, coordinator, reconciliation, paths, reader, writer, cleaner, configuration, conflict and
state repositories; the Placement, roster and rules stores and view models; shutdown; diagnostics; packaging rules. Dependencies, DI,
schemas, formats, retrieval and packaging are unchanged.

The probes in §3.4, §12 and §14.1 ran in a scratch project outside the repository and are not part of the test suite. The §3.4 case becomes a
permanent test in 43D2 (for Placement) and in the D9 fix (for drafts, notes and ERT).
