# RC.19 Stage 3 — Passdown layout

Status: implemented locally and accepted by the owner at `3d5f1bb`. Windows: the owner's check of Stages 1–4 was "All fine" overall (2026-12-31, `docs/windows-validation-rc19-stages1-4.md`). Not merged, not released.

| | |
|---|---|
| Branch | `feature/rc19-stage1-shared-look` (local) |
| Reviewed source baseline | `be5d171` (Stage 2, accepted) plus the changes of this stage |
| Dirty-tree caveats | None |
| Authorization | Owner's approval of 2026-12-31, Stage 3 only |
| Release status | RC.18 is published and frozen; this is for a later version. `<Version>` unchanged |
| Database schema / sync formats / PDF content | Unchanged (schema 19, envelope 1) |

## Closing the app twice

The owner asked that the second close never give up text entered after the warning.

- **Text changed between the two closes** already warned again. Now covered for prices, Early Ride Time, gate and manual times, counts and notes.
- **Two gaps found and corrected:** text typed while the closing save was running was not looked at, and after the decision to end the window could still be typed in for a few seconds while background work stopped. The first now holds the window and warns; in the second nothing can be typed any more.

## Layout

| Part | Now |
|---|---|
| Page bar | Print, Actions, Create PDF (primary, last). Save PDF, copies, PDF styles and the rest are under Actions |
| Overview | Rows of label and value under Hours and gates, Attendance and rides, Daily Feature, Also print. No source tags |
| Hours | One choice: Official, Manual, Private buyout. Official hours stay visible beside others; a changed gate time says "Changed" and "Normally …" |
| Products | Columns Print, Product, Official, Prints as. A changed price says "Changed" and offers "Use official" |
| Shows, Notes | Same content with fewer headings and boxes |
| Preview | One-line toolbar. Until the divider is moved, as wide as the window allows, up to a page at full size. Enlarge and Back to editing in smaller windows |
| Sync conflict message | "Compare and choose" opens the review |

Kept: older data, failed retrieval, failed saving and every unusual state are still in words.

## Differences from the approved prototype

- The boxes for another gate time stay visible instead of opening with a click.
- The menu is called Actions, and Edit Attractions keeps its name; both are the names in use.
- How fresh the official data is stays beside the tabs.
- The hours badge keeps its wording, "Open — Manual Override".
- In the smallest window the draft status takes a second line.

## Validation

| Check | Result |
|---|---|
| All screen tests (`tools/run-tests.sh ui`), 2026-12-31 | 3,334 passed, 1 failed: an updated check in `Phase35DShowsNotesPolishTests` could not read a self-closing element. The check was corrected and its class (17) passed |
| After that run: clipping of the preview's title (found on a picture), with its check | `Phase33PreviewMarkupTests` and `Phase33PreviewWindowTests` passed; the full run was not repeated |
| Documents 730, guards 35 | Passed |
| Domain, Application, Infrastructure | Not run: no source of theirs changed |
| Release build | 0 warnings, 0 errors |
| Pictures with synthetic data, 1920×1080, 1366×768, 960×640, Light and Dark | Rendered on the Mac; a selection looked at closely |
| Windows validation | At the stage's close: not executed. Later: owner, 2026-12-31, "All fine" overall for Stages 1–4, no per-check report |

Tests that named the old layout were changed to the approved one and still check the same behaviour. New: closing (`Rc19UnsavedTextTests`), the hours choice, "Use official", and the preview's width and Enlarge (`Phase33PdfPreviewViewModelTests`).

## Documentation maintenance

**Product specification:** Updated — §6.6, §10.2, §10.5, §10.8, §11.6, §12, §15.5.

**Architecture documentation:** Updated — `docs/architecture/desktop-ui.md`, `docs/architecture/application-lifecycle.md`.

## Known limitations and follow-ups

- Windows, Narrator and scaling are unchecked; the first Windows look is planned after Stage 4.
- A draft from an earlier version with both hours switches on shows the private buyout, which is the one that applied before. Making another choice switches the other off.
- A forced end (Windows shutting down, a crash, Task Manager) still doesn't ask.
