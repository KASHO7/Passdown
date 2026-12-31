# RC.19 Stage 1 — Shared look and sidebar

Status: implemented locally and accepted by the owner at `1114d09`. Windows: the owner's check of Stages 1–4 was "All fine" overall (2026-12-31, `docs/windows-validation-rc19-stages1-4.md`). Not merged, not released.

| | |
|---|---|
| Branch | `feature/rc19-stage1-shared-look` (local) |
| Reviewed source baseline | `78e1e87` (`main`) plus the changes of this branch |
| Dirty-tree caveats | None |
| Authorization | Owner's approval of the RC.19 build plan, 2026-12-30, Stage 1 only |
| Visual reference | The polished prototype A at `c5177c7` (local design branch) |
| Release status | RC.18 is published and frozen; this is for a later version. `<Version>` unchanged |
| Database schema / sync formats | Unchanged (schema 19, envelope 1) |

## Changes

- **Text:** five sizes (28, 20, 16, 14, 13) instead of the many fixed ones. Ordinary text is 14. The number inside the Calendar's Pass Perk mark is drawn with its icon and stays. PDFs are not touched.
- **Controls:** one page header, one joined date control (Passdown, Placement, Calendar), buttons, tabs and search fields 32 high. Hints in empty fields at full strength in Light and Dark.
- **Morning Message:** a page in the sidebar instead of a window over the Passdown. The Passdown's menu entry leads to it. Its content and the copied output are unchanged.
- **To decide:** in the sidebar on every page while a Personal Sync or Placement Sync conflict waits, with the number. One click opens the existing review. Nothing opens by itself and nothing is decided by the click.
- **Small windows:** the roster summary in Settings wraps instead of running under its search field, and "NOT PUBLISHED" in the Calendar takes two lines (in the smallest window it is still shortened, below).

## Decisions

- With conflicts in both syncs, Personal Sync's come first; the next click after deciding them opens Placement Sync's.
- Finalized versions of other computers aren't counted: nothing is decided about them, and History has its own count.
- The Morning Message waits until Placement has finished saving, so its picture has the latest names.

## Validation

| Check | Result |
|---|---|
| Screen tests (`tools/run-tests.sh ui`), 2026-12-30 | 3,287 passed in eight groups. In the full run the date bar test failed twice at 960×640 because the test font is wider than the real one; its class (67) passed after the check was corrected |
| Documents 730, guards 35 | Passed |
| Domain, Application, Infrastructure | Not run: no source of theirs changed |
| Release build | 0 warnings, 0 errors |
| Pictures with synthetic data, 1920×1080 and 960×640, Light and Dark | Rendered on the Mac and looked at |
| Windows validation | At the stage's close: not executed. Later: owner, 2026-12-31, "All fine" overall for Stages 1–4, no per-check report |

Tests changed because the approved behaviour changed: text sizes, eight sidebar entries instead of seven, Morning Message as a page. The Morning Message's preview text is left out of the real-window navigation tests: it has blank lines, on which the test text engine (not the application's) never finishes and runs out of memory. The view model tests and the rendered pictures cover it.

## Documentation maintenance

**Product specification:** Updated — §4.1, §16.4, §18.2, §18.3, §18.4, §24.3.

**Architecture documentation:** Updated — `docs/architecture/desktop-ui.md`.

## Known limitations and follow-ups

- Rendered pictures come from the Mac. Windows text rendering, scaling and Narrator are unchecked; the first Windows look is planned after Stage 4.
- The layouts of Dashboard, Passdown, Calendar, History, Insights and Print Shows belong to later stages, as does "Edit placement" in the Morning Message.
- The toolbar of the PDF preview still takes two lines at its usual width, as in RC.18 (Stage 3).
- In the smallest window some lines in Calendar cells are still shortened, as in RC.18 (Stage 5).
