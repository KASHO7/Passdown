# Phase 44B — Placement Insights: visual design

Status: **revision 2 (`b42c541`) approved by the owner on 2026-12-22 and built in [Phase 44B2](phase44b2-placement-insights-implementation.md).** The Breaker / Float choice (§3) stays a separate future phase. No application code was changed in this phase. Authorized on 2026-12-22 for visual design only. The owner reviewed revision 1 (`deed809`) the same day: a good foundation, but more a records viewer than an operational screen. Revision 2 replaces its pictures. Branch `feature/placement-insights-view`, created from `5d4a514`. `feature/placement-insights`, which holds the RC.17 content, was not changed. The [OneDrive checks of Phase 43E](windows-acceptance-phase43e.md) stay open.

The pictures are drawn, not taken from a working screen. They use the app's own colours, type sizes, row styles and sidebar. All names start with "Synthetic", and every count comes from one made-up schedule, so the screens agree with each other.

## 1. What the owner asked for

**Revision 2**

| Request | In the design |
|---|---|
| Narrower employee list | 204 wide instead of 330 (176 in a small window), with lower rows |
| All applicable locations, also with zero | People always lists all 11 locations in the usual order. A location that can't apply says why: "Supervisor & Above only" or "Closed for the whole period" |
| Frequency and last date easier to see | A small bar for each week of the period, taller for more dates. Last placed has a mark and "2 days ago" |
| Gaps without implying performance or qualifications | The same three marks everywhere: **Last 30 days**, **30 days ago or more**, **None saved**. No red, no warning signs, no target, no suggestion of who should go where |
| Names to check as a secondary action | In the **Actions** menu, with the number waiting. Its page has "Back to Insights" |
| Clean, compact styling kept | One toolbar line instead of two; no new cards or colours |
| Matrix for larger rosters and small windows | One line for each person instead of two, group filter and search. Drawn with 42 people, and at 960 × 640 |

**From the approval of Phase 44A, still in place**

| Refinement | In the design |
|---|---|
| Float separate from Opening, Closing and Breaker | Its own line and column. **Saved placements don't say which of the two someone was: §3** |
| Unique dates apart from assignments | "41 dates placed, at 3 locations · 77 assignments on those dates". The tables count dates, with Opening and Closing beside them |
| Experience matrix, with counts and last dates | Matrix |
| Confirmed historical aliases, saved assignments unchanged | Names to check, with undo |
| Name choices ready for synchronization later | §4 |
| Inactive employees | Their own group in People and Matrix, marked in Locations. Left out of Gaps, which is about the present roster |
| Not attendance, training or qualifications | One line at the bottom of every Insights screen |

## 2. The screens

Insights is the fourth Placement view, with four choices: People, Locations, Matrix and Gaps. The files are in [design/phase44b-placement-insights](design/phase44b-placement-insights/), each in Light and Dark.

| Picture | Shows |
|---|---|
| `1-people` | One person at every location: weekly bars, dates, Opening, Closing, last placed. Below, Breaker and Float, and links from the selected line to Day view |
| `1b-people-team-lead` | The same for a Team Lead, with Admissions One not applying |
| `1c-people-small-window` | 960 × 640: narrower bars. Opening and Closing move to the line for the selected location, below the table |
| `2-locations`, `2b-…-small-window` | One location: who was placed there, then the active people who weren't, with their last date |
| `3-matrix` | People against locations: number of dates, then the last date |
| `3b-matrix-42-people` | The same with 42 active people: about 22 are visible at once at 1280 × 860 |
| `3c-matrix-small-window` | 42 people at 960 × 640: names, headings and the detail line stay in place while the rest scrolls |
| `4-gaps`, `4b-…-small-window` | Every location: how many active people were last placed there within 30 days, longer ago, or have none saved. Selecting a location lists the names |
| `5-names-in-actions` | Where Names to check is opened |
| `6-names-to-check` | Settling a name; "Settled" beside it lists earlier choices with Undo |
| `7-day-breaker-float` | Day view with the proposed Breaker or Float choice (§3), unchanged from revision 1 |

**How the views differ:** People and Locations look at one person or place; Matrix compares the chosen period; Gaps ignores the period and looks at all saved dates, so its box sets the gap instead (30 days at first).

**Rules that keep it honest**

- **Dates** counts a date once, however many placements the person had on it. **Assignments** counts every field. Lines can't be added up to the total of dates, because one date can have several locations.
- The matrix shows dates, not assignments, so opening and closing on one day isn't counted double. The line below it gives assignments, Opening and Closing for the selected cell.
- The matrix's light background means only "placed in the last 30 days". It doesn't get stronger with the count.
- A location closed for the whole period has no column in the matrix, and the screen says so. In Gaps it isn't counted.
- Admissions One counts only Supervisor & Above in Gaps, following the existing rule. A name saved there against the rule still shows.
- Names not settled count for nobody. In Locations they have their own line, because an apparent gap can be an unsettled name.
- Alphabetical inside the roster groups. No sorting by count, shading by count, totals row, ranking, score or target.
- "None saved" is used, never "never worked here". A dash means the same in the matrix.
- The screen says **Matrix**, not "experience matrix": on screen, "experience" would suggest ability or qualification.
- A location named Training only shows who was placed there. It is no training record.
- An empty period, unreadable files, an unfinished restore and an open synchronization conflict use the messages Placement has today.

## 3. Breaker and Float

**The saved data can't separate them.** Placement has four fields, AM 1 to PM 2, together called "Breaker / Float". No field says which one is meant, and neither does the imported workbook. Guessing would make up history.

| Option | Effect |
|---|---|
| **A. Ask from now on (recommended)** | In Day view, each filled slot gets a small **Breaker / Float** choice (`7-day-breaker-float`). It is optional, and nothing is preselected. Insights then shows Breaker and Float. Earlier dates, and slots without a choice, stay under **Breaker or Float (not separated)** |
| B. Don't ask | One line, "Breaker / Float", for everything. No change to entering placements |

The pictures assume option A was in use from December 1.

Option A changes how placements are entered and stored, so it would be a phase of its own (44E). To settle there: clearing the name clears the choice; copying a day copies it; the placement picture stays as it is; and where the choice is stored, because RC.16 and RC.17 rewrite the Placement file with only what they know. Placement Sync's present check refuses new field names under a date's `breaker`, so the choice needs a field kind of its own, which older versions keep and pass on.

Insights doesn't have to wait for it. Without it, everything is shown under "Breaker or Float".

## 4. Name choices, ready for synchronization

Stored on this computer at first, but in a form that can be shared later without conversion:

| Point | Design |
|---|---|
| One entry for each text | Its key is calculated from the text (capitals and extra spaces ignored), so two computers that settle the same text meet in the same entry |
| What it holds | The text, and what it means: a roster entry's id, "not a person", or undone |
| Undo | Saved as "undone", not deleted, so an older copy can't bring the choice back |
| Different answers on two computers | A conflict to review. Neither wins by itself, and until then the text counts for nobody |
| Roster ids | The shared ids Placement Sync already uses, also for entries from before Phase 43D2A |
| Two roster entries for one person | The same kind of entry, from one roster entry to the other. Group, status and Admissions One rules of both stay |
| Older app versions | Placement Sync already keeps and passes on setup fields it doesn't know |

Saved placements are never changed by any of it. Synchronizing the choices comes only after 43E has passed.

## 5. Accessibility and speed

- Every table is reachable by keyboard, with the row and column spoken for each matrix cell. Colour is never the only sign: the last-placed marks differ in shape (filled, ring, dash), every bar has its number beside it, and each matrix cell has its date. A screen reader gets a sentence instead of the weekly bars.
- Text sizes and colours are the existing ones. The matrix's dates and headings are the smallest text (10.5) and need a check on Windows at 100%, 125% and 150%.
- The matrix draws only the rows in view, so a larger roster doesn't slow it.
- One calculation serves all four choices, about 10 ms for three made-up years ([Phase 44A](phase44a-placement-insights-plan.md) §6), so switching needs no waiting screen.

## 6. Next phases, each with its own go

| Phase | Content |
|---|---|
| **44B2** | Build Insights: People, Locations, Gaps and Matrix, with unmatched names listed |
| **44C** | Settling names, with undo and backup |
| **44E** | Breaker or Float choice in Day view, if option A is approved |
| **44D** | Synchronizing the name choices. Only after 43E has passed |

## 7. Decisions for the owner

| # | Decision | Recommendation |
|---|---|---|
| V1 | The look of the screens | Approve, or say what to change |
| V2 | Breaker and Float | Option A: ask from now on; earlier dates stay "not separated" |
| V3 | Gaps | Its own view, starting at 30 days |
| V4 | The name on screen | "Matrix" |

## 8. Review status

Source read for the design: Placement view, tokens and styles, Overview and Day pictures from the visual test tool, `PlacementModels`, `PlacementSyncKeys`. No test suite was run except the repository guards, because no code changed. Pictures were made on a Mac; the app on Windows uses Windows' font.

**Product specification:** Reviewed — no changes required. Nothing here exists in the application yet; the phase that builds it updates §24A.

**Architecture documentation:** Reviewed — no changes required.
