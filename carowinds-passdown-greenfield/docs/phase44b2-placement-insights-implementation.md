# Phase 44B2 — Placement Insights: People, Locations, Matrix, Gaps

Status: **implemented and tested on a Mac; waiting for the owner's review. Not tried on Windows.** Approved by the owner on 2026-12-22 with the [revision 2 designs](phase44b-placement-insights-visual-design.md) as the visual reference. Branch `feature/placement-insights-view`; reviewed source baseline `b42c541` plus this change. RC.17 stays on `feature/placement-insights` (`5d4a514`), untouched, and the [OneDrive checks of Phase 43E](windows-acceptance-phase43e.md) stay open. No package was built; nothing was pushed, merged, tagged or published.

## 1. The owner's requirements

| Requirement | Result |
|---|---|
| Compact layout, bars, location colours, neutral marks, dates that open | As drawn; §3 lists the differences |
| One shared calculation | `PlacementInsights`; a test compares the numbers of People, Locations and Matrix for the same person, and another recounts random history by hand |
| Matrix readable, names and headings in place, sideways scrolling, large rosters | Counts 13.5, dates and headings 11.5. With 300 people a test finds only the lines in view realized |
| Period counts apart from last dates | "Last placed (all dates)". A matrix cell without a date in the period says "none in this period · last Feb 13" |
| History kept whatever the role or status is now | A Team Lead's old Admissions One dates and inactive people's dates are shown |
| Unresolved names and incomplete history said | On every view, as a line in Locations, inside Gaps, and in Names to check |
| Combined locations not counted twice | Tested with the real combining of Phase 43D3A on two simulated computers |
| Never rewrite, never infer | No write path. A test compares every file byte for byte |
| Breaker and Float | One line, "Not separated", with AM and PM |

## 2. Counting rules

Those of the plan (§3): only dates before today; one person in one field on one date is one assignment; a closed location isn't counted; names match the roster exactly or count for nobody. A location is "Closed for the whole period" only when nobody was placed there and it was closed on every date with a placement; a location that follows the park's hours is never assumed closed.

## 3. Differences from the pictures

- Breaker and Float are one line instead of three, as decided.
- "Over 30 days ago" instead of "30 days ago or more", which overlapped "Last 30 days" on the thirtieth day.
- The second line of the table heading says "(all dates)" beside Last placed.
- Dates are followed by Opening, Closing or both.
- Gaps says "Closed for the last 30 days" instead of a closing date, which isn't always saved.
- The matrix shows about 19 people at 1280 × 860 and about 10 at 960 × 640 (drawn: 22 and 13), because its columns and the line below are a little larger.
- Names to check only lists the names and their dates. **Settling them, with undo, is the next phase (44C).** Until then a misspelling can be corrected on its date in Day view.

## 4. Validation

- **New automated tests:** 25 for the calculation, 2 with real files and combining, 19 for the views, 6 in a real window (keyboard, scrolling, large roster, three widths), 1 for a change received from another computer.
- **Full suite:** 7,939 passed, 0 failed (7,886 before), in the usual parts with the six real-window classes run alone; Release build without warnings. After that run only one heading text and its layout changed, and the real-window class and the Insights tests were run again.
- **Pictures of the real screens** in Light and Dark at 1280 × 860 and 960 × 640, compared with the designs: `artifacts/review/phase44b2` (not in Git). They showed a fault the first tests had missed: Locations lost its selected line and dates. It was corrected and has a test.
- **Speed** on a Mac, three years and 40,515 made-up assignments, 200 people: reading and counting everything with People drawn about 0.2 s; opening the matrix 36 ms; changing its period 13 ms; scrolling a page 7 ms. The size of the roster makes little difference.
- **Not done:** Windows, screen reader and display scaling.

## 5. The owner's check, when a package exists

1. Open Placement → Insights. Pick someone you know well: do the locations and last dates look right? Select a date: it opens in Day view, and Insights comes back to the same person.
2. Open Matrix. Scroll down and sideways: names and headings stay. Is the text easy to read?
3. Open Gaps and one location. Do the names under each heading look right?
4. Open Actions → Names to check. Are these really names that aren't on the roster?

## 6. Impact review

**Product specification:** Updated — new §24A.15; §24A.2 (the view switch) and §24A.9A (reference).

**Architecture documentation:** Updated — `docs/architecture/desktop-ui.md`. No change to dependencies, registrations, schemas, file formats, synchronization, retrieval, PDF output or startup and shutdown.
