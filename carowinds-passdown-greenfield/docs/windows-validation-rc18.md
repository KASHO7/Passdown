# Windows plan for RC.18

Status: **run on Windows and accepted by the owner overall on 2026-12-30.** One plan for everything RC.18 owed on Windows. The unsigned local package `RC18-Combined-Check`
is built from `main` `e06197c` and brings its own guided checklist, which took the place of the lists below while testing. Results of older packages don't count for it.
Part E is still open: it belongs to the installation of RC.18 on each operational computer.

## Result

- The owner performed all 15 scenarios of the package's checklist, including the overnight check and the synchronization of two computers through OneDrive.
- The owner's overall result, in their words: "It works".
- **Results of individual scenarios were not reported separately**, so none is recorded as passed by itself.
- The owner accepts this overall result for the outstanding Windows validation of Placement, Placement Insights, Personal Sync, Placement Sync, the print buffer, the updater, and park
  hours and pricing.
- The limits stated in this plan, in the package's checklist and in the linked records stay as they are.

The package holds for `e06197c`. The parts below are kept as they were planned.

## How the package's checklist differs

Two things the checklist does differently, and why:

- **Part C in two halves.** The updater that runs belongs to the offered version. The only published offer is RC.17: its updater doesn't know Not Now, and it can't
  open the new database. So the screens are checked with that offer, made unusable after the download, and the new updater is checked by itself: told Not Now, then
  installing the test version over an older test copy. Pressing Not Now while an updater is already waiting stays covered by automated tests only.
- **The upgrade from RC.17 is required, not repeated.** The data of the Stage 5 kit was already in database format 19 by mistake, which RC.17 refuses to open, so that scenario can't have
  shown an upgrade. The new data is in format 18; the released RC.17 source opens it.

## Before you start

- Use a **test Windows account** and made-up names. Never the everyday account: the test app upgrades that account's database.
- Don't install an update the test app offers, except in part C.
- **Stop and report** if a name, text, hour or price disappears or changes without asking. Leave everything as it is.
- Report "all fine" for a part, or the numbers that differed. A part you skip stays open; it isn't counted as passed.

| Part | What | Time | Needs |
|---|---|---|---|
| A | Everyday use, Placement and Insights | 30 min | One computer |
| B | Park hours | 15 min and waiting | One computer, a day the park is open |
| C | Updating and closing | 25 min | An offered test update |
| D | Two computers with OneDrive | 1 hour, mostly waiting | Two computers, a test OneDrive |
| P | Printing | 20 min | A real printer, RC.17 for comparison |
| E | Backup and restore on **each** operational computer | 15 min each | Before RC.18 is installed there |

## A. Everyday use, Placement and Insights

| # | Do | You should see |
|---|---|---|
| 1 | Start RC.17 in the test account, save a Passdown and a placement, and close it. Start the test app. | Both are there. History opens its old PDFs. |
| 2 | Settings → Admissions Roster: add four people. Placement → Day: type three letters of a name and pick it with the mouse. Change the date and come back. | The full name is there. |
| 3 | Enter names on several dates before today, one of them misspelled. Open Week and Overview. | The same placements everywhere. |
| 4 | Placement → **Insights**: look at People, Locations, Matrix and Gaps. Click a date of a person. | The numbers match what you entered; the date opens in Day. |
| 5 | Actions → **Names to check**. | The misspelled name with its date. Nothing can be changed there. |
| 6 | Placement → Day: open the **⋯** menu of a location, choose **Set for a date range…**, pick Closed and a few dates, and save. | Those dates show it closed in Day and Week. |
| 7 | Switch Light and Dark in Placement and Insights, then try 125% and 150% scaling and a small window. | Everything can be read and reached; names and headings of the Matrix stay in place. |
| 8 | Morning Message: check the preview, copy the placement picture and paste it into a Teams chat with yourself. | The text and the picture match the date's placement. |

## B. Park hours

The five checks in [windows-checklist-park-hours.md](windows-checklist-park-hours.md), with this package.

## C. Updating and closing

How the test update is offered is prepared together with the package.

| # | Do | You should see |
|---|---|---|
| 1 | Type a name in Settings → Admissions Roster without adding it. Close the app. Close it again. | First it stays open, shows the name and says that closing again discards it. Then it closes. |
| 2 | Open Early Ride Time and change the rides without saving. Choose Restart and Install. | The update is postponed, the message names Early Ride Time, the text is still there. |
| 3 | Read the message. Is it clear what happens if you close the app now? | Your opinion: clear, or what was unclear. |
| 4 | Save that change. With both syncs on, change a placement and wait 10 seconds. | Both syncs still work after the postponed update. |
| 5 | After check 2 or a similar postponed update choose **Not Now**, then close the app within three minutes. Start it again. | It says the update won't be installed. The same version opens again and no update is installed. Install Update still offers it, without a new download as long as the app stays open. |
| 6 | Try Restart and Install with: a note being written, a time half typed in the Passdown, a price typed in the small price window. | For each: whether the text was kept, asked about, or lost. A loss is corrected before release. |
| 7 | Save everything and choose Restart and Install. | The app closes, updates and starts again. Everything is there. |

## D. Two computers with OneDrive

The five checks in [windows-acceptance-phase43e.md](windows-acceptance-phase43e.md), with this package on both computers instead of the one named there.

## P. Printing

The app now draws every printed page through one reused piece of memory ([record](print-band-buffer.md)). The Mac tests compare its pixels; only Windows has the printer.
Use made-up content. Print the comparison pages with RC.17 first, from the same Passdown with the same template and printer.

| # | Do | You should see |
|---|---|---|
| 1 | Print a one-page Passdown on the real printer, with RC.17 and with the test app. Lay them side by side. | Same size, position, sharpness and colours. No thin lines across the page, nothing cut off. |
| 2 | Add notes until the Passdown has at least three pages. Print it on the real printer. | All pages, in order, each with its own content, nothing left over from another page. |
| 3 | Print the same long Passdown to **Microsoft Print to PDF**, with both apps. Open both files at 200%. | The same pages and the same look. |
| 4 | In the print window choose pages 2 to 3 and two copies. Then print again at once, without closing the app. | The chosen pages, twice, both times. |
| 5 | Repeat check 2 with the Compact and the Modern template (Print to PDF is enough). | Complete pages in each. |
| 6 | Press Print and cancel the print window. Press Print, choose Microsoft Print to PDF and cancel **Save As**. Then print normally. | Nothing is printed and no error appears after a cancellation. The last print is complete. |
| 7 | Turn the printer off or disconnect it, then print. Turn it on again and print once more. | Windows holds the job or the app says that it failed; the app goes on working, and the next print is complete. |

## E. Before RC.18 is installed on an operational computer

Open. The combined check doesn't replace it.

On each one: make a backup with the helper and do its test restore, as described in [operational-data-backup.md](operational-data-backup.md). Then save
everything, close open editors, leave the app idle, and update. Update all computers that share a folder together.

The test accounts and test folders are kept until RC.18 is released.

## Automated only

Not asked of the owner because the tests cover them: lost folder identity, damaged shared files, restoring older data with Placement Sync on, an
update with entries kept by an earlier run, and future park hours when an answer has none.
