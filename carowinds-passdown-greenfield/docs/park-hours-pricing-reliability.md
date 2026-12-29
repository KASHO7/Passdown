# Park hours and pricing reliability

Status: merged as PR #37 (`main` `e2eb885`), not released, not checked on Windows.
Authorized by the product owner on 2026-12-28, after a read-only investigation the same day. Reviewed source baseline: `e8a152b`.

## What went wrong

| | Situation | Before |
|---|---|---|
| A | The park closes early or stays open longer | Today's hours were asked for only by the four-hour check or Check Online. Selecting the date didn't ask, because it had been checked since 6:00 AM. |
| B | Hours corrected after the day's last check | Never fetched automatically: the refresh window starts at today, a past date isn't checked by selecting it, and the historical backfill counts a check made on the day itself as done. Finalization froze the stored hours before any online check. |
| C | The source answers without hours | The verified hours were erased. Prices have been protected against this since RC.15, hours were not. |

The RC.15 pricing correction (`1be060d`) didn't cause this. Hours and prices are stored and fetched separately, and the hours code
had not changed since. Why late hours seemed to arrive before is not known.

## Correction

- **A.** `ParkHoursCheck` asks for today's hours only, 30 minutes after they were last asked for by anything, while the app is open.
  Prices keep the four-hour schedule. It doesn't touch the sources' schedule rows, so it never postpones that schedule.
- **B.** The same check asks for an ended date once more from 12:05 AM Eastern, for up to seven ended dates when the app was closed.
  If it fails, it is repeated with a later half-hourly check. Before a Passdown is finalized automatically, its hours are asked for
  unless that happened since 6:00 AM of the next day. That step takes at most 15 seconds for all dates together and never stops
  finalization: without an answer the stored hours are frozen, as before. Closing the app during it leaves the date for the next start.
- **C.** `VerifiedParkHoursRetention`: for today and past dates an answer without main-gate hours (not published, unavailable) is kept as
  the latest attempt only. The hours, or a confirmed closure, stay, marked as older information. New hours and an official closure always replace them.
  For a future date a single-date answer can still take the hours back, as approved for published schedules (Phase 22E.1); the next check
  that lists hours brings them back.

**Closed for the day or closed for the night.** Only the source's own `isParkClosed` means a closure. The app never concludes one from
the time of day or from missing hours. Past files of open days keep `isParkClosed: false` and their hours
([source record](retrieval/park-hours-source.md)), so the ordinary end of a day doesn't set it.

Unchanged: manual hours (they stay in effect; official hours update beneath them), prices, finalized records and their PDFs, database schema,
shared files, settings, dependencies and the scheduled task's own times.

## Open

- **Does the source publish early closings?** For the one date checked, yes: December 27, 2026 was published as closing at 2:00 PM instead of
  8:00 PM ([source record](retrieval/park-hours-source.md)). When it was published during that day is not known. Manual hours remain the way when it comes late.
- Keep verified hours of a **future** date too when an answer has none, marked as older; valid revisions and official closures take precedence. Preferred by the owner
  on 2026-12-28 for the combined RC.18 validation, not implemented.
- A correction published after the last check (12:05 AM, or the one before finalization) arrives only with Check Online for that date. It
  never changes a finalized record.
- A computer that is off or offline gets the hours when it is next open and online.

## Tests

`ParkHoursReliabilityTests` (29: real adapters, refresh, finalizer and SQLite with made-up answers), `ParkHoursKeptPresentationTests` (2),
one composition test. In the first version, with its three parts switched off, 18 of 26 failed. `PostClosingPricingRetentionTests` had one test that expected the
hours to be erased; its expectation follows the owner's decision. Windows: [checklist](windows-checklist-park-hours.md), not run.

The independent review (2026-12-28) found that the new checks could replace a confirmed closure by an answer without hours just before
finalization, and that a failed hours check made selecting today ask for prices too. Both are corrected and tested; the review's own tests had shown them.
