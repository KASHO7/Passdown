# RC.19 Stage 4 — Dashboard and Morning Message

Status: implemented locally and accepted by the owner at `d57f738`. Windows: the owner's check of Stages 1–4 was "All fine" overall (2026-12-31, `docs/windows-validation-rc19-stages1-4.md`). Not merged, not released.

| | |
|---|---|
| Branch | `feature/rc19-stage1-shared-look` (local) |
| Reviewed source baseline | `3d5f1bb` (Stage 3, accepted) plus the changes of this stage |
| Dirty-tree caveats | None |
| Authorization | Owner's approval of 2026-12-31: Stage 4 and the Windows test package for Stages 1–4 |
| Release status | RC.18 is published and frozen; this is for a later version. `<Version>` unchanged |
| Database schema / sync formats / message output | Unchanged (schema 19, envelope 1) |

## What changed

| Part | Now |
|---|---|
| Dashboard | Title and date, then hours and gates as the largest values. "Today's work" lists Placement, Morning Message and Passdown with where each stands and an Open button; the next one is primary. Plain sections instead of cards |
| Maximized at 1080p | Three columns: work and notes, shows, and weather with prices and perks |
| Morning Message | "Edit placement" beside the preview heading. "Copied 9:12 AM ET", with "changed since" when it would read differently |
| Placement | "Back to Morning Message" under the title, only after Edit placement |

Counting rules, dates and failure cases: spec §8 and §24.3.

## Differences from the approved prototype

- The Dashboard's buttons name their page ("Open Placement"), so they can be told apart by a screen reader and keyboard.
- "Not copied since the app was opened" instead of "Not copied yet": the app doesn't keep this after closing, and other computers don't know it.
- "Edit placement" stands beside the preview heading, where it stays in view, not inside the scrolling preview.
- A location without an automatic status is not listed as missing; the prototype's made-up locations were all simply open or closed.
- "Yesterday closed early" is not there: it needs the changed hours of Stage 5.

## Validation

| Check | Result |
|---|---|
| All tests (`tools/run-tests.sh all`), 2026-12-31 | 8,954 passed, 0 failed: Domain 533, Application 1,767, Infrastructure 2,575, Documents 730, screens 3,349 |
| Release build | 0 warnings, 0 errors |
| Pictures with synthetic data, 1920×1080, 1366×768, 960×640, Light and Dark | Rendered on the Mac; a selection looked at closely |
| Windows validation | At the stage's close: not executed. Later: owner, 2026-12-31, "All fine" overall for Stages 1–4, no per-check report |

New: `PlacementDayProgressTests` (what counts as open and missing) and `Rc19DashboardWorkTests` (today's work, dates, the way to Placement and back, text and names that
can't be saved, copied and changed since, message output). Tests that named the old Dashboard's cards and order were changed to the approved ones; the retired-feature check
now allows the Dashboard and Placement only a status and one link to the message.

## Documentation maintenance

**Product specification:** Updated — §8, §24.3.

**Architecture documentation:** Updated — `docs/architecture/desktop-ui.md`.

## Known limitations and follow-ups

- Windows, Narrator and scaling are unchecked; the test package for Stages 1–4 is `docs/windows-validation-rc19-stages1-4.md`.
- If the Passdown shows another date, the Dashboard says when today's message was copied, but not whether it changed since.
