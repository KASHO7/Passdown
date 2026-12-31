# RC.19 Stage 6 — Changed hours, Pass Perks and Deals in History

Status: implemented locally. Accepted by the owner on 2026-12-31 at `22b6863`. Windows: the owner's final check was "All fine" overall (2026-12-31, `docs/windows-validation-rc19.md`). Not merged, not released.

| | |
|---|---|
| Branch | `feature/rc19-stage1-shared-look` (local) |
| Reviewed source baseline | `35fae7d` (Stage 5, accepted) plus the changes of this stage |
| Dirty-tree caveats | None |
| Authorization | Owner's approval of 2026-12-31: Stage 6 only |
| Release status | RC.18 is published and frozen; this is for a later version. `<Version>` unchanged |
| Database schema / sync formats | Unchanged (schema 19, envelope 1). Additive fields in two existing documents |

## What changed

| Part | Now |
|---|---|
| Keeping | Perks and deals are never dropped; the 400-day limit is gone |
| Changes | A changed deal keeps its earlier price and wording. Perks already kept theirs; both now keep when the new version was first seen, and times they weren't listed |
| Ending | Only a successful check that could tell marks an end, and its day is kept for deals too |
| History | Sections Passdowns, Changed hours, Pass Perks, Deals; search by date, month, year, name, price or published words |
| Finalized Passdown | Hours, perks and deals recorded around its date beside it, marked as not part of the record |
| Calendar search | Same rules: also months, years, prices and wording |

Rules: spec §9.3 and §14.5. Storage: `docs/architecture/data-and-persistence.md`.

## Is the existing storage reliable enough?

Two weaknesses were found and corrected; no schema change was needed.

| Case | Before | Now | Test |
|---|---|---|---|
| Stored record can't be read | Replaced by a new one | Kept aside, said to be unreadable | `AnUnreadableDocument_IsKeptAside` |
| Two writers at once | The later could overwrite the earlier | Read, merged and saved in one transaction | `WritersAtOnce_LoseNothing` |
| Failure while merging or saving | Old record stayed | Same, also with a record being moved aside; a retry works | `AFailureWhileMergingOrWriting_…` |
| Failed, empty or partly read check | An empty answer ended every deal | Ends nothing | `AnEmptyIncompleteOrPartlyReadCheck_EndsNothing` |

A sudden loss of power was not simulated. Measured once on the Mac with 600 deals of five versions each (6 MB, far more than expected in ten years): about 50 ms to merge and save, 25 ms to read.

## Differences from the approved prototype

- A list with a page beside it, as for Passdowns, instead of a table with a side panel.
- "Show in Calendar" is only at changed hours: a perk or deal has no single date.
- The day an item was first missing, and pauses, are shown as well.

## Validation

| Check | Result |
|---|---|
| Screen tests (`tools/run-tests.sh ui`), 2026-12-31 | 3,369 passed, 0 failed |
| Application, storage and domain tests | 1,816, 2,592 and 533 passed, 0 failed |
| Project rule tests | 35 passed |
| PDF tests | Not run: that code didn't change |
| Release build | 0 warnings, 0 errors |
| Pictures with synthetic data, 1920×1080 and 960×640, Light and Dark | Rendered on the Mac; a selection looked at closely |
| Windows validation | NOT EXECUTED |

The first full screen run had one failure, in a new test of this stage: it read live bindings in a group without a real window. It moved to the real-window group and now also covers a small window and the keyboard; the full screen run was repeated.

Changed expectation, for the approved rule: `HistoryRetention_DropsVeryOldRemovedPerks` became `RemovedPerks_AreKeptForGood`.

## Documentation maintenance

**Product specification:** Updated — §9.3, §14.4, new §14.5, §16.3, §22.7.

**Architecture documentation:** Updated — `data-and-persistence.md`, `retrieval-and-refresh.md`, `desktop-ui.md`.

## Known limitations and follow-ups

- What an earlier version dropped or replaced can't be brought back: perks and deals older than 400 days, and earlier prices of deals.
- Changes are seen only when the application checks, and each computer has its own record.
- A deal the park lists under a new number is a new deal here.
- Going back to RC.18 and checking there drops the new details and applies the 400-day limit again.
- Windows, Narrator and scaling are unchecked for this stage; they belong to the check after Stage 9.
