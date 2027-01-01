# RC.19 GitHub release notes

Body of the GitHub prerelease **"Carowinds Operations v0.1.0-rc.19"** (tag `v0.1.0-rc.19`, prerelease, not latest).
Posted 2027-01-01T07:17:53Z with the owner's approval ([record](rc19-release-preparation.md) §9). The body is everything below the line.

---

# Carowinds Operations RC.19 — Clearer Screens and History Update

This update makes the everyday screens easier to read, keeps past hours, perks and deals in History, and asks before typed text would be lost.

## Before You Update

- Make a backup first: close the app, use Back Up Operational Data in the app's folder, and test it with Restore Operational Data.
- Update all computers that share a sync folder together.

## New

- History has Changed hours, Pass Perks and Deals beside the finalized Passdowns. Search by date, month, name, price or words, also offline. Perks are grouped by month; click a month to close or open it.
- Calendar marks early closings, extended hours and closed days, shows the first and the final hours, and has a search. Try "closed early".
- The Dashboard shows where today's Placement, Morning Message and Passdown stand, and says when the park closed early the day before.
- Morning Message has its own place in the navigation. Edit placement opens that day's Placement, and Back to Morning Message returns with the new names.
- "To decide" appears in the navigation while a synchronization conflict waits for you.

## Improved

- Larger, more even text and calmer pages everywhere, in Light and Dark.
- Passdown: one choice for official, manual or private buyout hours, a larger preview, and Print beside Create PDF.
- Leaving a page, date or window with unsaved text asks first: keep editing, save or don't save.
- Placement can show the roster beside the day, with who isn't placed yet (use the Roster button if it is hidden). Insights shows 30 days, 90 days, This year and All saved side by side, with this year by month. Matrix and Gaps are gone.
- Print Shows uses the largest text that fits one page, and says so when it needs more pages.
- Import from Excel recognizes more ways of writing the headings. Its preview lists every location with the columns used, and what isn't imported.
- Everyday tickets such as Park Ticket and Bring-A-Friend are no longer listed as deals unless something is special about them.

## Fixes

- The Gold Pass price is read from the price shown on the official page. The price history may show this correction as a change.
- Closing the app a second time no longer gives up text typed after the first warning.

## Good to Know

- Each computer keeps its own record of hours, perks and deals. It begins with the first online check after this update and is not shared through Personal Sync.
- Some early closings, perks and deals of 2026 come with the app and are marked that way. Other earlier ones aren't known.
- A change is seen only when the app checks online. If the app was closed that day, it may only say that the hours changed.
- If Windows shuts down or the app is forced to end, text you are still typing can be lost.

## Compatibility

- Coming from rc.18, this version does not change the database, and the Personal Sync format is unchanged. Coming from rc.17 or older, the database is changed once, after a checked copy.
- Going back to rc.18 is not recommended: it can drop the new details of perks and deals, and those not seen for 400 days.

Your drafts, notes, History PDFs, prices, Placement, Personal Sync settings and appearance choice are kept.

## Install / update

- **First:** close the app and double-click **Back Up Operational Data** in the app's folder, then test the backup with **Restore Operational Data**.
- **From RC.18:** Settings → Application Updates → Check for Updates → Install Update → Restart and Install.
- **From RC.17 or older:** that version has no backup helpers and can't protect unsaved text while it updates. Extract this ZIP into a separate, new folder,
  make and test the backup from there without opening the app, then save everything and update.
- **By hand:** after the backup, run `Carowinds.Passdown.Desktop.exe` from a new folder. Windows 11 x64; nothing else to install.
- An installation of a LOCALTEST pre-release test build of RC.18 or RC.19 will not be offered this version in-app; extract the ZIP instead.
- SHA-256 (ZIP): `89e35bd6d98c9453ada3f68507ef7cf196a2c2ec0fad43ae00e682c0cc5ea4fc`
- The `.update.json` / `.update.json.sig` files are the signed update manifest used by the in-app updater.

## If an update is interrupted

Download the complete ZIP again, extract it into a new folder and open Carowinds Operations from there. Do not start it from the old folder and do not
delete your data. If records are missing or the app does not start, ask whoever supports this app before you continue.

## Verification

- Automated: 9,099 deterministic tests passed, 0 skipped; clean Release build, 0 warnings.
- Windows: the product owner checked unsigned test builds in two parts (Stages 1–4, then the rest). Overall result both times: "All fine". Results of
  single checks were not reported.
- The product owner also ran this exact package on Windows; all 5 short checks passed.
- The RC.18 → RC.19 in-app update is untested until publication, because it needs the published files. It is checked right after.

Source commit: `179d1e2`. Prerelease, Windows x64 portable.
