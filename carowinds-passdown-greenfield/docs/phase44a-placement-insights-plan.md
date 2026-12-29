# Phase 44A — Placement Insights: plan

Status: **approved by the owner on 2026-12-22 with refinements. Nothing is implemented, and no application code was changed.** The refinements and the screen designs are in [Phase 44B](phase44b-placement-insights-visual-design.md); where the two differ, that document applies. Requested by the owner on 2026-12-22 ("Start the plan"). Branch then `feature/placement-insights`, now `feature/placement-insights-view`, reviewed source baseline `0c4c69b`. Proposed for a release after RC.17.

## 1. What it is for

Placement already keeps every saved date. Overview can search it, but shows a list of dates, one match per date. To answer "how often was this person at Guest Services?", someone has to count by hand. Insights would count.

| Question | Answer shown |
|---|---|
| Where has this person been placed? | Their locations, how often, and the last date at each |
| Who has been placed at this location? | The people, how often, and the last date of each |
| Who hasn't been there for a while? | The active roster members with their last date at the location, or "None in this period" |

It describes what was saved. It never says who *should* be placed somewhere.

## 2. What the saved data can and can't say

Checked in the source; the owner's records are on Windows and were not read.

| Fact | Consequence |
|---|---|
| A placement is a plan. Nobody records who actually came | The screens say "placed", never "worked" or "attended" |
| There are Opening and Closing names, but no times per person | Counts of shifts and dates, never hours |
| Future dates can be filled in | Only dates before today count |
| A field holds text, not a roster entry; "A / B" or "A, B" is two people | Names are matched to the roster (§4) |
| Renaming someone on the roster doesn't change saved dates | Dates from before the rename no longer match, until they are linked (§4) |
| Some older entries can be half-typed names (defect repaired in Phase 43A) | They are shown separately, and never guessed |
| Imported workbook dates have names exactly as they were typed there | The same |
| The roster knows today's group and active status, not earlier ones | "Supervisor" or "Team Lead" is the present group and is labelled that way |
| Breaker / Float has four slots and no location | Counted on its own line, not as a location |

## 3. The screen

A fourth choice in Placement beside Day, Week and Overview: **Insights**. Read-only. Nothing opens by itself, and Overview stays as it is.

- **At the top:** People or Locations, a period, and a search box.
- **Period:** last 30 days, last 90 days, this year, all saved dates. Starts with the last 90 days. The number of dates that have a placement is always shown, so that small numbers aren't over-read.
- **People:** the roster in alphabetical order, never by count. Selecting one shows the detail.
- **Locations:** in the order used in Placement, hidden ones last if they have history.

Example of the detail, with made-up numbers:

> **Synthetic Rivera** · Supervisor & Above · last 90 days (62 dates with a placement)
>
> | Location | Opening | Closing | Last placed |
> |---|---|---|---|
> | Admissions One | 9 | 4 | Dec 14 |
> | Guest Services | 3 | 6 | Dec 18 |
> | Breaker / Float | 5 | | Dec 9 |
>
> Placed on 24 dates.

Selecting a line lists its dates, and selecting a date opens it in Day view. Every number can be checked that way.

**How it counts**

1. One person in one field on one date is one placement. Two fields on one date are two placements on one date, so the total of dates is shown separately.
2. A location set to Closed for the date isn't counted, even if names are still saved there. The roster panel already does the same.
3. Combined locations count as one. Renamed or hidden locations keep their history.
4. Only saved values count: not what is being typed, nor an entry that couldn't be saved. With an open synchronization conflict, this computer's value counts and a line says so.
5. If the Placement or roster file can't be read, Insights says so instead of showing zeros.

## 4. Names: who is the same person

**Exact match only.** A saved name belongs to a roster entry if it is the same text, ignoring capitals and extra spaces. That is the rule used today everywhere in Placement. Initials, first names and similar names are never matched by the app.

**Everything else is listed, not dropped.** A line such as "14 placements have names that aren't on the roster" opens **Names to check**: each text, how often, and when. Until it is settled, it counts for nobody, and the person's detail can't silently look complete.

For each text the owner can choose:

| Choice | Effect |
|---|---|
| **This is…** a roster person | Counts for that person |
| **Not a person** ("Training", "TBD") | Left out |
| **Leave it** | Stays in the list |

- The choice applies to every date with that text. The dates and how many are shown first. If one text meant different people on different dates ("Kim"), leave it, or correct those dates in Day view.
- **Saved placements are never rewritten.** The choice can be undone at any time.
- It changes only the counts. It doesn't affect suggestions, eligibility for Admissions One, the picture or the Morning Message.
- A name on the roster always comes first. If a linked text later becomes a new person's roster name, the link stops and the text is listed again.
- Two roster entries for one person can be linked the same way. This settles the question left open on 2026-12-20 (Phase 43D3A, decision 2). Both entries stay, each with its own group and status.

## 5. Privacy and fair use

- No new information about anyone is collected. It is the saved placements, counted.
- But counts per person can look like a judgement. So there is no ranking, score, comparison between people, target, or colour for "too many" or "too few", and a note says that placements aren't attendance or hours.
- Everyone who can open the app under this Windows account can see it, as with Overview today.
- No copy, print or export at first. Names and links never enter logs, diagnostics or the release package.

The owner should check whether workplace rules allow looking at placement counts per person. This document can't answer that.

## 6. How it would be built

| Part | Proposal |
|---|---|
| Counting | A pure calculation in the Application layer over `IPlacementStore.LoadRangeAsync` and the roster, with `PlacementEligibility.Names` and `AdmissionsRoster.Find`, so there is one rule for names |
| Results | Calculated when needed and never stored, so they can't be out of date |
| Links | A new local file, version 1, with the file safety of the other Placement files. Not in the roster file: RC.16 and RC.17 rewrite that file with only what they know, which would drop the links |
| Backups | The Placement backup has a fixed list of files, so the new one must be added. Restoring an older backup without it keeps the links |
| Database, drafts, PDF, Personal Sync | Unchanged. No new dependency, nothing online |

**Speed.** Measured with a throwaway program on made-up data (three years, all 11 locations and four breaker slots filled, 28,845 placements): about 10 ms per calculation, 25 ms the first time, on a Mac and without reading the file. No stored index is needed. Windows isn't measured.

**Synchronization, later.** Links stay on one computer at first. Placement Sync already keeps and passes on kinds of setup fields it doesn't know (`PlacementSyncKeys.IsKnown`), so links can be added within the present format. RC.17 computers would carry them without using them. That should wait until actual OneDrive has been tested (43E).

## 7. Phases, each with its own go

| Phase | Content | Size |
|---|---|---|
| **44B** | Pictures of the screen for approval first. Then Insights, read-only, with unmatched names listed but not yet linkable | Medium |
| **44C** | Names to check: link, not a person, undo; the new file and its backup | Medium |
| **44D** | Links through Placement Sync. Only after 43E has passed | Small to medium |

44B is useful alone, and shows how many names really need linking before 44C is built.

**Keeping RC.17 as tested.** Despite its name, `feature/placement-insights` now holds the RC.17 content. Before 44B starts, Insights gets a branch of its own from here, so RC.17 can be released without it.

**Tests:** counting rules one by one; shared fields; closed, combined, hidden and renamed locations; dates on both sides of today; unmatched, half-typed and linked names; unreadable files; marker names absent from logs, diagnostics and packages; the owner's dates byte-for-byte unchanged after every use; keyboard use, both themes and scaling. Windows: one short checklist of at most ten everyday checks, together for 44B and 44C if the owner prefers.

**Not part of it:** suggesting or assigning people, forecasts, staffing levels, attendance, hours, performance, sharing with others, other departments. Specification §24A.9 stays in force.

## 8. Decisions for the owner

"Approve all" accepts every recommendation.

| # | Decision | Recommendation |
|---|---|---|
| D1 | What it answers | The three questions of §1 |
| D2 | Where | A fourth view in Placement; Overview unchanged |
| D3 | What counts | Saved placements before today; Opening, Closing and Breaker separately; closed locations left out (§3) |
| D4 | Names | Exact match only; everything else listed and settled only by you, without changing saved dates (§4) |
| D5 | Fair use | Alphabetical; no ranking, scores or export; "placed", not "worked" (§5) |
| D6 | Starting period | Last 90 days |
| D7 | Links on other computers | This computer only at first; synchronized later, after 43E |
| D8 | Release | After RC.17, on its own branch |

**Approved on 2026-12-22**, all eight, with the refinements in [Phase 44B](phase44b-placement-insights-visual-design.md) §1. The owner authorized the visual design only.

## 9. Review status

Reviewed against source: `PlacementModels`, `PlacementRosterStatus`, `PlacementEligibility`, `AdmissionsRoster`, `PlacementOverviewViewModel`, `FilePlacementStore`, `FileAdmissionsRosterStore`, `FilePlacementBackupStore`, `PlacementSyncKeys`, `release-content-rules.json` (the new file’s name must be added there). The timing program is not part of the repository. No test suite was run, because no code changed.

**Product specification:** Reviewed — no changes required. This is a proposal. If approved, 44B adds a section to §24A and updates §24A.2 and §24A.9; 44C also updates §24A.8.

**Architecture documentation:** Reviewed — no changes required. Nothing described there has changed.
