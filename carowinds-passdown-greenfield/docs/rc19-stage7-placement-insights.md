# RC.19 Stage 7 — Daily Placement and Placement Insights

Status: accepted by the owner on 2026-12-31 at `e7ebf8b`; the Insights design was approved before it was built. Windows: the owner's final check was "All fine" overall (2026-12-31, `docs/windows-validation-rc19.md`). Not merged, not released.

| | |
|---|---|
| Branch | `feature/rc19-stage1-shared-look` (local) |
| Reviewed source baseline | `22b6863` (Stage 6, accepted) plus the changes of this stage |
| Dirty-tree caveats | None |
| Authorization | Owner's approval of 2026-12-31: Stage 7 only; People and Locations design approved the same day |
| Release status | RC.18 is published and frozen; this is for a later version. `<Version>` unchanged |
| Database schema / sync formats | Unchanged (schema 19, envelope 1). Placement files unchanged |

## Owner decisions

- Matrix and Gaps go. **This year** and every other period stay (correction of 2026-12-31 to the build plan, which had removed it).
- The presentation was shown first (`docs/design/rc19-stage7-insights/Insights-Proposal.html`) and approved without changes.

## What changed

| Part | Now |
|---|---|
| Day view | Park hours on their own line above the table; the table keeps a readable width; Copy Picture beside Actions |
| Roster panel | Beside the day at first on a wide window, name and place on one line; over the table only on request in a narrow one. A saved choice is kept |
| Insights, both lists | Dates of all four periods side by side, the chosen one bold; most often with its share; used of possible; last placed |
| Insights, details | This year so far as a number and by month, always; every location or person with four counts; counts and dates of the chosen line |
| Location details | Never placed and longest ago first, said to be an order by date and not a suggestion |
| Removed | Matrix, Gaps, their options, drawing controls, weekly bars and recency marks, tests, scenes and measurements |

Rules: spec §24A.2, §24A.14 and §24A.15. The calculation (`PlacementInsights`) counts as before; only `DatesByMonth` was added.

## Do the numbers still agree?

`EveryNumberShown_IsTheCalculations_InAllFourPeriods` compares every count on screen, for each person, location and period of about 375 random dates, with the calculation. `RandomHistory_MatchesACountByHand` still checks the calculation against a separate count. `Months_AreTheDatesOfThisYear_Exactly` ties the months to This year.

## Differences from the approved design

- The bars are a little shorter at 1920×1080, so that no standard location name is cut.
- Months before the first saved date have no number, and the text says "from the first saved date".
- In the smallest window with the navigation open, the details show the chosen period and This year only.
- In the smallest window the search box is on a second line.

## Validation

| Check | Result |
|---|---|
| Screen tests (`tools/run-tests.sh ui`), 2026-12-31 | 3,374 passed, 0 failed |
| Application tests | 1,812 passed, 0 failed |
| Storage tests | 2,591 passed, 1 failed: the specification named this record before it was written. Repeated with the project rule tests, which contain it |
| Project rule tests | 35 passed, after this record was added |
| Domain and PDF tests | Not run: that code didn't change |
| Release build | 0 warnings, 0 errors |
| Pictures with synthetic data, 1920×1080, 1366×768 and 960×640, Light and Dark | Rendered on the Mac; a selection looked at closely |
| Speed on the Mac, 42 people and three years of dates | Opening Insights 255 ms, changing the period 115 ms, another person 57 ms (medians) |
| Windows validation | NOT EXECUTED |

Changed expectations, for the approved rules: tests of Matrix, Gaps, weekly bars and recency marks went with the features. The tests of people, locations, names, hidden places, Breaker and Float and dates stay, with the new layout's values.

## Documentation maintenance

**Product specification:** Updated — §24A.2, §24A.14, §24A.15.

**Architecture documentation:** Updated — `desktop-ui.md`.

## Known limitations and follow-ups

- Week and Overview keep their layout.
- Settling who an unknown name is (Phase 44C) stays deferred; Names to check is a list only.
- Windows, Narrator and scaling are unchecked for this stage; they belong to the check after Stage 9.
