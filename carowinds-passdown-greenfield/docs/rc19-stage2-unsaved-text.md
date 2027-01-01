# RC.19 Stage 2 — Unsaved text

Status: implemented locally and accepted by the owner at `be5d171`. Windows: the owner's check of Stages 1–4 was "All fine" overall (2026-12-31, `docs/windows-validation-rc19-stages1-4.md`). Not merged, not released.

| | |
|---|---|
| Branch | `feature/rc19-stage1-shared-look` (local) |
| Reviewed source baseline | `1114d09` (Stage 1, accepted) plus the changes of this stage |
| Dirty-tree caveats | None |
| Authorization | Owner's approval of 2026-12-30, Stage 2 only |
| Release status | RC.18 is published and frozen; this is for a later version. `<Version>` unchanged |
| Database schema / sync formats | Unchanged (schema 19, envelope 1) |

## Behaviour

One question, "Save what you typed?", with what was typed and three answers: **Keep editing** (has the focus; Escape too), **Don't save**, **Save**. An entry that can't be saved as it is says why and offers **Leave without it** instead of the last two.

| Text | Asked when | Before |
|---|---|---|
| Price in the price editor | Page, date, tab, Cancel, Escape, click outside, scrolling, searching, another price | Dropped |
| Early Ride Time | Page, date, Cancel | Dropped by Cancel and a date change |
| Gate, manual and buyout times, attendance, pre-solds that aren't valid | Page, date | Dropped by a date change |
| Operational note | Page, Cancel, ×, Escape | Other pages were off; Cancel dropped it |
| Placement locations; roster names being added as a list or renamed | Cancel | Dropped |

- Nothing typed, typed back, or saved: no question. Values that are valid save by themselves as before.
- A save that fails keeps the page, the date and the text, with the editor's own message.
- With two texts, each is asked about; if the second is kept, the first is kept as well.
- Newer official data, Personal Sync and Check Online wait while a price is being typed.
- Closing the app also warns about a typed note, a typed price and a time still in its field. A second close within about two minutes ends the app; later it warns again.

## Decisions

- Entries that aren't valid are not asked about when only the Passdown tab changes: the text stays in its field. The prototype asked there too.
- Text refused because of a sync conflict isn't asked about on the way to Settings, where the conflict is decided. It stays in its editor.
- Names pasted as a list for the roster offer no Save, because adding them needs the preview first.

## Validation

| Check | Result |
|---|---|
| All screen tests (`tools/run-tests.sh ui`), 2026-12-30 | 3,311 passed, 1 failed: `Phase35AShellStateTests` still expected the page buttons to be off. The test was corrected and its class (25) passed; the application's code did not change afterwards, so the full run was not repeated |
| Added after that run: Cancel for locations and roster names | Passed with their class (62) |
| Documents 730, guards 35 | Passed |
| Domain, Application, Infrastructure | Not run: no source of theirs changed |
| Release build | 0 warnings, 0 errors |
| Pictures of the question with synthetic data, 1920×1080 and 960×640, Light and Dark | Rendered on the Mac; three of the twelve looked at closely |
| Windows validation | At the stage's close: not executed. Later: owner, 2026-12-31, "All fine" overall for Stages 1–4, no per-check report |

Tests changed because the approved behaviour changed, each now checking more than before: the page buttons ask instead of being off while a note is typed (`MainViewModelNavigationTests`, `UnsavedTextProtectionTests`, `Rc19SharedLookTests`, `RefusedTextTests`, `Phase35AShellStateTests`); a typed note counts when the app closes; half a time and an open price are asked about on the way to Settings (`Phase15ERealWindowLayoutTests`, `Rc18_…`). New: `Rc19UnsavedTextTests`.

## Documentation maintenance

**Product specification:** Updated — §5, §10 (closing the app), §18.4, §20.3.

**Architecture documentation:** Updated — `docs/architecture/desktop-ui.md`, `docs/architecture/application-lifecycle.md`, and the limits in `docs/updater-unsaved-text-protection.md`.

## Known limitations and follow-ups

- Windows, Narrator and scaling are unchecked; the first Windows look is planned after Stage 4.
- A forced end (Windows shutting down, a crash, Task Manager) still doesn't ask.
- The texts in Placement and the Morning Message save by themselves or keep their text when the page is left, as before, so they aren't asked about there.
- Choosing a date range for a Placement location has only pickers and no typed text; Cancel closes it without a question, as before.
