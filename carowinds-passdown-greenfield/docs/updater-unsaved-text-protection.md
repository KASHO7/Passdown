# Unsaved text when updating or closing

Status: merged as PR #38 (`main` `e5c39a1`), released in RC.18; accepted on Windows overall in the combined check of 2026-12-30.
Approved by the product owner on 2026-12-29 (parts A, B and C, including ordinary closing). Reviewed source baseline: `e2eb885`.

## What went wrong

| | Situation | Before |
|---|---|---|
| 1 | Something typed while Restart and Install worked, whose save failed | The app closed anyway and the text was lost without a word |
| 2 | Placement could not be saved, or held a name that isn't allowed | Ignored: the update and closing went on |
| 3 | Values typed in the Early Ride Time panel, not saved | Counted as saved unless a save had already failed |
| 4 | Morning Message could not be saved | Never checked when the app ended; after closing the overlay the text was gone |
| 5 | A roster name typed but not added, a pasted list, an open rename | Never checked |
| 6 | A count or time in the Passdown that isn't valid | Marked, but dropped without a word when the app ended |
| 7 | Placement entries that could not be saved, screen left and opened again | The stored placement replaced them |

## Correction

- **A. No input while the update is prepared.** The window's content is disabled from Restart and Install until the app ends or the
  update is postponed for any reason, including an unexpected error.
- **B. One check for everything typed** (`MainViewModel.FlushPendingEditsAsync`): Passdown, Morning Message and Placement are saved, a running
  save is waited for and its result counts. Early Ride Time values, location changes and roster names that still need their own Save or Add are not saved on the
  user's behalf, and a count or time that isn't valid can't be. While anything is left, the update is postponed and `UnsavedPlaces` names where. The text stays as typed.
- **C. The app stays open when the last save fails.** Personal Sync and the check of the History files start again. The updater is a separate
  program and by then already waits for the app to end. The message says until when: closing the app before that installs the update; afterwards nothing is
  installed until Restart and Install is chosen again. A retry uses the waiting updater and never starts a second one; in the
  last seconds, when it is unclear whether it still waits, the user is asked to try again in a minute. The updater itself is unchanged.
- **Ordinary closing** uses the same check. The first close shows the first place that holds unsaved text, names the others and says
  that closing again **discards** it, and also when a waiting update is then installed. A second close with the same text always ends the app. Different text is warned about again. The warning goes as soon as nothing is unsaved there any more.

Unchanged: updater program, database schema, shared files, dependencies, version, finalized records, autosave times.

## The update from RC.17 to RC.18

It is started by RC.17 and still closes the way RC.17 does; none of this protects it. **Before that update: save everything, close every open editor
(Early Ride Time, notes, roster, locations), wait for "Saved", and leave the app alone until it restarts.** The protection applies to updates started from RC.18 on.
A checked backup and a tried restoration on each operational computer remain required before RC.18 is installed ([operational-data-backup.md](operational-data-backup.md)).

## Limits

The first three were removed in RC.19 Stage 2 ([rc19-stage2-unsaved-text.md](rc19-stage2-unsaved-text.md); local, not released). They still describe RC.18.

- A new or changed operational note that was typed but never saved is not warned about on ordinary closing, as before. A note whose save failed is. An update can't be
  started while a note is being edited.
- A time in the Passdown is taken over when its field is left (Tab, Enter or a click elsewhere). One still being typed when the window is closed isn't
  seen, as before; found by reading, not part of this approval. Restart and Install can't meet it: choosing it leaves the field.
- A price typed in the small price window and not saved is discarded when that window closes, as before.
- A forced end (Windows shutting down, a crash, Task Manager) doesn't ask.
- After a postponed update, closing the app within the time stated installs it. Since the [RC.18 final corrections](rc18-final-corrections.md) **Not Now** cancels that.

## Tests

`UnsavedTextProtectionTests` (45, real update panel, shell, shutdown handler and editors; made-up data), and additions to
`PersonalSyncCoordinatorTests` and `HistoryFolderCheckTests` for the restart of Personal Sync. Its first 30 tests also ran against the source of `e2eb885`, with a shim that
only makes them compile: 29 failed; one of these (the updater's waiting time) fails there only because the value didn't exist.

The independent review (2026-12-29) found no loss in Placement, Early Ride Time, Morning Message or the roster, and five smaller defects in the first version: an invalid count was still
dropped; the close warning stayed after the text was saved; Early Ride Time text typed and erased counted as unsaved; the first sync after a postponed
update could be missing when a stopped sync was stuck; an error while showing the warning could have kept the app from closing. All are corrected. The first four were shown by
the review's own tests and have regression tests now; the last was found by reading.
Its check of these corrections, by reading, found that removing an Early Ride Time override and an invalid time in a switched-off field counted as unsaved, and a second way
to miss that sync. These are corrected and tested too.

## Carried into the combined RC.18 validation

No package of its own. On Windows, about ten minutes, in the test account with made-up names:

| # | Do | You should see |
|---|---|---|
| 1 | In Settings → Admissions Roster type a name without adding it. Close the app. Close it again. | First: the app stays open, shows the name, and says that closing again discards it. Then it closes. |
| 2 | Open Early Ride Time in Passdown and change the rides without saving. When an update is offered, choose Restart and Install. | The update is postponed, the message names Early Ride Time, the text is still there, and everything can be used. |
| 3 | Save or cancel that change. Choose Restart and Install again. | The app closes, updates and starts again. Your entries are there. |

Checks 2 and 3 need an update started from RC.18 or a later test build. Also carried over:

- the five checks of [park hours and pricing](windows-checklist-park-hours.md);
- future park hours and two intermittent tests, since corrected: [RC.18 final corrections](rc18-final-corrections.md).

**When the Placement branches are integrated, check this again:** they change the shell, the shutdown handler and the Placement screen, and Placement Sync must also
start again after a postponed update.

## Maintenance

**Product specification:** Updated — §10.8 and §20.3 (owner approval of 2026-12-29).
**Architecture documentation:** Updated — `application-lifecycle.md` and `updates-and-release.md`.
