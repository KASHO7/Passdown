# RC.19 Stage 9 — Remaining screens, Excel import, final check

Status: implemented locally and accepted by the owner on 2026-12-31 at `cc23e8c`, with all follow-ups. Windows: the owner's final check was "All fine" overall (2026-12-31, `docs/windows-validation-rc19.md`). Not merged, not released.

| | |
|---|---|
| Branch | `feature/rc19-stage1-shared-look` (local) |
| Reviewed source baseline | `8e7b9ea` (Stage 8, accepted), the import correction `ad75de6`, and the changes of this stage |
| Dirty-tree caveats | None |
| Authorization | Owner's approval of 2026-12-31: Stage 9 only |
| Release status | RC.18 is published and frozen; this is for a later version. `<Version>` unchanged |
| Database schema / sync formats | Unchanged (schema 19, envelope 1) |

## Placement import from Excel (own commit, `ad75de6`)

The owner saw the import fill only one Admissions field. With made-up workbooks this happens when the headings aren't written exactly as the application's own names:

| Workbook | Before | Now |
|---|---|---|
| Layout documented in phase 40 | Everything imported | The same |
| Headings with the number first ("1220 Access Control") | Only Admissions One, Training and Administration | Everything |
| Headings with "Admissions" in front | Only Admissions One | Everything |
| One column per location | The next location's name went into Close | Each name in its own field |
| Breaker in two columns | The next location's names were taken as breakers | Only the breaker columns |
| No Open/Close row | The first date was lost | Kept |
| Text dates without a year | Could land in the wrong year | The sheet's year |
| Rows without a date, other columns, a date twice | Skipped without a word | Named in the preview |

The preview lists each location with the columns its opening and closing names come from and on how many dates, or "Not found in this sheet", and what isn't imported. Dates that already have something saved are still kept whole; the preview says so. Rules: spec §24A.7.

**Not proven:** which of these the owner's workbook has. It wasn't opened. The preview will show it (check 5 of the Windows plan).

## Remaining screens

| Screen | Now |
|---|---|
| Operational Notes | Status on a row only in All; no "No additional detail entered." in the list; dates said once; shorter texts; the explanation box is gone, its rule is in the page's subtitle |
| Personal Sync comparison | Each field that differs is bold and says "Different" |
| Settings | Plain words instead of "merge-only", "Associate drafts" and "Conflict attention needed"; no second "Settings" title |
| Season Price History | Column titles as elsewhere |
| Placement Sync, backups, details, What's New, the question about unsaved text | Checked; already use the shared look, unchanged |

No function, saved data, rule or sync behaviour changed on these screens.

## Follow-up of 2026-12-31 (owner's requests)

| Request | Now |
|---|---|
| Perks by month | Month headings in History, newest first |
| Bring-A-Friend and Park Ticket are no deals | Left out of History's Deals and the Calendar unless something is special; still recorded and found by name |
| Season Pass buying and renewal offers | Read from the official Season Pass page. On 2026-12-31 it had: renew 12/1–12/31 with a free Daily Fast Lane Plus (Gold, Prestige), free upgrade to Gold until 12/31, Gold $95 (saves $14), Prestige renewal $239. Offers gone from the site can't be added |
| Close and open a perk month | Click or keyboard; a quick second click counts too |
| Past perks and deals on the website | Official site read on 2026-12-31 (page list, perks, offers, event and news pages). It shows only the current month of perks; the Black Friday address now leads to the season passes. Found and built in: December perks, the September Appreciation Weekend page, the end of the Season Pass Sale (September 7). From official pages the project saved earlier: November perks and Black Friday (2026-11-21), the sale's prices (2026-08-20). Perks of January to October otherwise not found |
| December 23 and 24 | Owner: both were planned to be open and stayed closed. The official schedule saved on 2026-10-17 has 12–8 PM for the 23rd and says closed for the 24th, so the planned hours of the 24th, 12–8 PM, are the owner's |
| Earlier early closings | The official files of all 207 days from March 25 to October 17 were read (public, no personal data); they hold only the last published hours. The planned hours came from the owner's Admissions record (April 5, July 13 and 23, August 2, 4, 6, 21; only date, planned and closing hours were used). It agrees with the official files, except August 2: the owner confirmed 7 PM; the 7:30 PM of the official file is shown with it. July 13 and 23 and the planned hours of October 10 (11 AM to midnight) were confirmed by the owner. The Internet Archive lists copies of Carowinds' perks and offers pages, but none could be opened (2026-12-31). May 23 in that record is the water park, which is not part of changed hours (spec §9.4) |

Found on the way and corrected (owner: Gold is $95, the same as Silver): the products list took the hidden headline price of a card that shows choices ($99); it now takes the visible one ($95, regular $109). The row keeps its identity, so the price history will show the correction as a change.

## All nine stages

| Stage | Accepted | Record |
|---|---|---|
| 1 Shared look and sidebar | `1114d09` | [record](rc19-stage1-shared-look.md) |
| 2 Unsaved text | `be5d171` | [record](rc19-stage2-unsaved-text.md) |
| 3 Passdown | `3d5f1bb` | [record](rc19-stage3-passdown.md) |
| 4 Dashboard and Morning Message | `d57f738` | [record](rc19-stage4-dashboard-morning-message.md) |
| 5 Changed hours and Calendar | `35fae7d` | [record](rc19-stage5-changed-hours.md) |
| 6 History | `22b6863` | [record](rc19-stage6-history.md) |
| 7 Placement and Insights | `e7ebf8b` | [record](rc19-stage7-placement-insights.md) |
| 8 Print Shows | `8e7b9ea` | [record](rc19-stage8-print-shows.md) |
| 9 This stage | `cc23e8c` | This record |

Approved changes of scope: Excel stays the shared planning tool; no placement panel in the Morning Message, only the link; Matrix and Gaps removed, "This year" kept (2026-12-31); readability before one page; changed hours, perks and deals are kept for good and not shared between computers; no closure reason.

Compared with RC.18, only two files of the sync feature differ, both of its Settings screen. No package, project file or packaging script changed.

## Validation

| Check | Result |
|---|---|
| Complete automated run from a clean build, 2026-12-31 | 9,074 passed, 0 failed, 0 skipped: domain 533, application 1,812, storage 2,611, PDF 740, screens 3,378. 0 warnings |
| Follow-ups of 2026-12-31, complete run from a clean build | 9,091 passed, 0 failed, 0 skipped: domain 533, application 1,815, storage 2,618, PDF 740, screens 3,385. 0 warnings |
| Import | Synthetic workbooks for every row of the table above, renamed locations, protected dates |
| Pictures with synthetic data, 1920×1080 and 960×640, Light and Dark | Notes, Settings, comparison, price history and import preview rendered on the Mac; a selection looked at closely |
| Windows test package | Current one built from `0ea1cbe` with the follow-ups, contents and real-ZIP test passed; identity in the [Windows plan](windows-validation-rc19.md) |
| Windows validation of stages 5 to 9 | Owner, 2026-12-31, "All fine" overall; no result per check reported |

Changed expectations: a test wanted three lines in every row of the Notes list; it now wants two for a note without details and three with, and that the placeholder is gone. It failed in the first complete run and passed in the second. Two tests look for the new wording in Settings.

## Documentation maintenance

**Product specification:** Updated — §14.5, §16.4, §24A.7.

**Architecture documentation:** Updated — `desktop-ui.md`, `domain-and-application.md`.

## Known limitations and follow-ups

- The import reads the layout "date in column A, a heading per location, Open/Close below". Another layout is reported as not found, not guessed.
- A date with one saved name keeps its other fields empty on import (owner's rule, phase 40).
- History begins with the first check after installing; each computer has its own ([Stage 5](rc19-stage5-changed-hours.md), [Stage 6](rc19-stage6-history.md)).
- Going back to RC.18 and checking there applies its 400-day limit again and drops the new details of perks and deals.
- Week and Overview keep their layout; settling unknown names (phase 44C) stays deferred.
- The Windows result is overall only; printer, scaling, Narrator and OneDrive were not reported one by one: [Windows plan](windows-validation-rc19.md).
