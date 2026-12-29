# RC.18 final corrections

Status: implemented locally on `fix/rc18-final-corrections` (from `main` `a608fc9`). Not pushed, not released, not checked on Windows.
Authorized by the owner on 2026-12-29 (RC.18 FINAL CORRECTIONS, A to D).

## A. Unsaved input when Restart and Install is chosen

No loss caused by an update was found, so the application was not changed for this. Checked on the Mac: the time in the real main window with typed input, the price in the real window with its text set by the test, the notes with the real view models of the shell:

| Typed, not saved | What happens |
|---|---|
| A note being written or changed | The section buttons are blocked, so Settings and Restart and Install can't be reached |
| A note whose save failed | Settings opens; the update is postponed, names Operational Notes and keeps the text |
| A time half typed in the Passdown | Opening Settings leaves the field: a usable time is taken over, an unusable one postpones the update |
| A price in the small price window | The window closes on the first click outside it, like Cancel, on the Passdown page and before Settings can be opened. The price is discarded then, not by the update |

The tests move to Settings by focus and command, not by a simulated mouse click. Clicks and focus on Windows stay in the
[Windows plan](windows-validation-rc18.md), C6. The ordinary behaviour of the price window, and closing with an open note, belong to UI/UX WINS.

## B. Not Now

**Before:** after a postponed update the started updater kept waiting for three minutes, and closing the app in that time installed the update, also after Not Now.

**Now:** Not Now writes a small file beside the update request. The waiting updater looks for it twice a second and ends without installing.

- The updater changes nothing while the app runs, and only the running app can cancel. It looks a last time after the app has closed and before its first change;
  from then on nothing stops it. So an installation that has begun is never interrupted.
- The download stays. Install Update goes straight to Restart and Install; the updater still checks every file.
- A new attempt first waits until the cancelled updater has said that it ended (up to five seconds, otherwise it asks to try again in a minute). There are never two.
- If the file can't be written, the app says that the update couldn't be cancelled and that closing within four minutes may still install it.
- The updater's three minutes also run while the computer sleeps, as the app's do. Not Now tells any updater that has not said it ended, however late.
- A cancelled attempt isn't reported as a failed update at the next start.

The updater is part of the **new** version, so this works for updates started from RC.18 on. It does not apply to the update from RC.17 to RC.18.

## C. Verified park hours of future dates

An answer without hours no longer erases verified hours, or a confirmed closure, of a future date. They stay with their first verification time and are shown as
older information. New hours and an official closure replace them. A date that never had hours stays "not published". This replaces the rule of Phase 22E.1 that a single-date answer
could take future hours back. Hours kept from a month listing were already kept, but looked freshly verified; they are marked as older now too.

The background check of past dates now records an answer without hours as well. Otherwise a date whose hours were kept would have been asked for again at every start of the app.

Manual hours, ticket prices and finalized records are untouched. No request was made to the official source.

**Limit:** Placement and the days of the Calendar grid show hours without their age, as they always have for older hours. The age is on Dashboard, Passdown and the Calendar's selected date.

## D. Intermittent tests

Both were problems of the tests. The application was not changed, no time limit was raised and no assertion removed.

- **Sync retry** (`FolderUnavailable_SchedulesRetry_WithIncreasingBackoff_CappedAtScheduleEnd`): confirmed. It read the retry number as soon as the sync pass was counted, but the number is
  published when the pass has ended. With a delay of 50 ms added between the two, the old test failed as in the log (expected 2, actual 1) and the corrected one passed.
- **Print preview hang** (`Print_WhenTheDateChangesMidGeneration_PrintsNothing`): the cause of a hang is confirmed. Setting up the headless window system left its queue as the place where the
  first test thread continues, and nothing empties that queue in the tests. A test on that thread waited for ever, its own time limit included. Run alone, the test hung every time before
  (six of six in the audit of December, and again now, as did a second preview test); after the setup gives the thread back as it found it, six of six runs passed. That the stops of
  2026-12-24 and 2026-12-26 were this hang is likely, not proven: no trace of them exists. The application has a running queue and can't hang this way.

## Checks

- **Complete run** on `8568b30` (Mac, 2026-12-29): 8,859 passed, none failed or skipped, clean build without warnings. Only this document changed afterwards.
- **Before and after** (made-up data): the new tests for Not Now, future hours and the sync retry failed on the old code and pass now; so did both preview tests, each alone.
- **Independent review** of `81aab85`: no data loss, no interrupted installation, no way left to erase verified hours. It found that after the computer slept Not Now could
  do nothing without a word (medium), a missing or wrong message when cancelling fails, repeated requests for past dates with kept hours, and too strong a claim about the tests of
  part A in this record. All are corrected, the first three with tests that failed before. These corrections were tested, not reviewed again.
- **Known and left:** the message of a postponed update names the last safe moment for installing by closing (after about 160 seconds). The updater gives up only after three minutes, so closing
  in between may still install. **Not Now** is the sure way to prevent it.

## Maintenance

**Product specification:** Updated — park hours (§7.5) and §20.3, owner authorization of 2026-12-29.
**Architecture documentation:** Updated — `updates-and-release.md`, `retrieval-and-refresh.md`, `testing-and-performance.md`.
