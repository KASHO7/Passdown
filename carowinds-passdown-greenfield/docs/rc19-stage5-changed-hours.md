# RC.19 Stage 5 — Changed hours and Calendar

Status: accepted by the owner at `35fae7d` on 2026-12-31, with its differences and limitations. Windows: the owner's final check was "All fine" overall (2026-12-31, `docs/windows-validation-rc19.md`). Not merged, not released.

| | |
|---|---|
| Branch | `feature/rc19-stage1-shared-look` (local) |
| Reviewed source baseline | `8e48b12` (Stage 4 and its Windows kit, accepted) plus the changes of this stage |
| Dirty-tree caveats | None |
| Authorization | Owner's approval of 2026-12-31: Stage 5 only |
| Release status | RC.18 is published and frozen; this is for a later version. `<Version>` unchanged |
| Database schema / sync formats | Unchanged (schema 19, envelope 1). New documents, version 1, in an existing table |

## What changed

| Part | Now |
|---|---|
| Recording | Every version of a date's official hours is kept with the times it was seen, in the same transaction that replaces the hours |
| Calendar month | Words for changed hours and for a missing final Passdown; larger days in a maximized window; short words in narrow days |
| Calendar panel | First and final hours, when each was seen, how sure it is; or what this computer can say about the date. Deals seen around the date |
| Calendar search | A date, "closed early", "extended", "all deals", or part of a perk's or deal's name |
| Dashboard | One line when the day before was cut short or closed |

Rules, wording and the three known dates: spec §9.4. Storage: `docs/architecture/data-and-persistence.md`.

## Is the existing storage reliable enough?

The owner approved it only if an interruption, retry or crash can't lose the original hours or invent a change. It holds, because the hours and their history are in one database file and one transaction:

| Case | Result | Test |
|---|---|---|
| Either write fails | Neither is kept; the next check completes both | `WhenEitherWriteFails_…` (four places) |
| Ended before the commit | The original hours stay | `AWriteCutOffBeforeItsCommit_…` |
| The same answer again | Nothing added | `TheSameAnswerAgain_AddsNothing` |
| Several writers at once | No version lost | `TwoWritersAtOnce_…` |
| Failed, blank or damaged answer | Nothing recorded | `FailedChecks_BlankAnswers_…` |
| Record damaged or from a newer version | Kept aside, new hours saved | `ARecordThatCannotBeRead_…` |
| Hours saved by RC.18 | Become the first ones, with their time | `HoursSavedByAnEarlierVersion_…` |

A sudden loss of power was not simulated; SQLite's own journal covers it as for all other data.

## Differences from the approved prototype

- A change this computer saw reads "Closing moved 6 h earlier", not "Closed 6 h early": the published schedule doesn't prove when the park closed.
- There are no All / Changed hours / Perks / Deals filter buttons over the month; the search covers them.
- The line about since when schedules are known is with the date and the search results, not under the month.

## Validation

| Check | Result |
|---|---|
| Screen tests (`tools/run-tests.sh ui`), 2026-12-31 | 3,360 passed, 0 failed |
| Application, storage and PDF tests | 1,802, 2,589 and 730 passed, 0 failed |
| Project rule tests | 35 passed |
| Domain tests | Not run: that code didn't change |
| Release build | 0 warnings, 0 errors |
| Pictures with synthetic data, 1920×1080 and 960×640, Light and Dark | Rendered on the Mac; a selection looked at closely |
| Windows validation | NOT EXECUTED |

The first full screen run had one failure: `Phase9EIntegrationTests` built its database from a hand-written list that ended at migration 9, without the table the history uses. The application always runs all 19. The list was completed; no assertion changed.

Changed expectations, all for approved changes: state labels in ordinary letters ("Not published"), "Finalized" no longer in the day cell (now asserted in its accessible name), and two markup lines that moved.

## Documentation maintenance

**Product specification:** Updated — §7.5, §8, §9.2, new §9.4, §16.3, §22.5.

**Architecture documentation:** Updated — `data-and-persistence.md`, `retrieval-and-refresh.md`, `desktop-ui.md`.

## Known limitations and follow-ups

- Recording begins with the first check after this version is installed. Earlier changes, other than the three, aren't known.
- A change is seen only when the application checks; "Change seen" is that time, not when it was published. If the application was closed on the day, it can only say "Hours changed".
- Each computer has its own record, so they can differ.
- Perks and deals are still dropped 400 days after they were last seen; keeping them for good, and deal revisions, is Stage 6 (done there, `rc19-stage6-history.md`).
- Windows, Narrator and scaling are unchecked for this stage; they belong to the check after Stage 9.
