# RC.19 Stage 8 — Print Shows on one page

Status: accepted by the owner on 2026-12-31 at `8e7b9ea`, with its differences. Windows: the owner's final check was "All fine" overall (2026-12-31, `docs/windows-validation-rc19.md`). Not merged, not released.

| | |
|---|---|
| Branch | `feature/rc19-stage1-shared-look` (local) |
| Reviewed source baseline | `e7ebf8b` (Stage 7, accepted) plus the changes of this stage |
| Dirty-tree caveats | None |
| Authorization | Owner's approval of 2026-12-31: Stage 8 only |
| Release status | RC.18 is published and frozen; this is for a later version. `<Version>` unchanged |
| Database schema / sync formats | Unchanged (schema 19, envelope 1) |

## What changed

| Part | Now |
|---|---|
| Size | The largest text, 20 down to 12 points, with which the whole schedule fits one US Letter page |
| Layout | One list; two columns when that allows text at least 1 point larger, or is the only way to fit |
| Too long | The fewest pages that hold it, again with the largest text; Print Shows says why in words |
| Window | The whole page is visible at 1920×1080 without scrolling |

Content, order, the official source, the source note, Print, Save PDF and the file name are as before. The Associate Passdown PDF and its printing, including the print buffer of RC.18, are not touched. Rules: spec §12.1.

Measured with made-up schedules of one to six times per show, some long names and some without a venue:

| Shows | Before | Now |
|---|---|---|
| 6 | 1 page, 14 pt | 1 page, 20 pt |
| 12 | 1 page | 1 page, 16.5 pt, two columns |
| 16 | 2 pages | 1 page, 14.25 pt, two columns |
| 20 | 2 pages or more | 1 page, 12.25 pt, two columns |
| 26 | 2 pages or more | 2 pages, 16.5 pt, two columns |
| 60 | several | 3 pages, 12 pt, two columns |

Only the six-show size and the page count for 16 were known from the earlier version; the others weren't measured again. Creating the document took under 0.2 seconds on the Mac in each case, in the background.

## Differences from the approved prototype

- The smallest text is 12 points for names and times. The prototype went down to about 10, and its venues to under 8, which is smaller than what the application already printed.
- Two columns also come into use before one column is at its smallest, when the text is clearly larger that way.

## Validation

| Check | Result |
|---|---|
| Printout tests | 33 passed: 1, 6, 12, 16, 20, 26 and 60 shows, 44 times for one show, a show longer than a page, a word of 63 letters. Each word counted against the schedule, no word over another, all inside the margins, no text below 9 points |
| PDF, screen and project rule tests, 2026-12-31 | 740 PDF tests, 3,374 screen tests and 35 project rule tests passed |
| Application, storage and domain tests | Not run: that code didn't change |
| Release build | 0 warnings, 0 errors |
| Pictures with synthetic data, 1920×1080 and 960×640, Light and Dark | Rendered on the Mac; a selection looked at closely |
| Paper from a printer; Windows validation | NOT EXECUTED |

Changed expectations: two tests looked for a show's name on one line; longer names now wrap at the larger size, so every word is looked for instead.

## Documentation maintenance

**Product specification:** Updated — §12.1.

**Architecture documentation:** Updated — `pdf-and-printing.md`, `desktop-ui.md`.

## Known limitations and follow-ups

- How many shows fit depends on names and times; about 20 did here.
- The page margins are 0.58 and 0.64 inch, down from 0.75. Real printers are checked after Stage 9.
- The existing Placement import from Excel is recorded in the Stage 9 plan, not touched here.
