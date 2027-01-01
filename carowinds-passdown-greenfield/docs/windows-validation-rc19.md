# Windows check: RC.19

Status: **accepted by the owner on 2026-12-31, "All fine" overall.** 10 checks, about 75 minutes; check 10 needs a second computer. You can stop after any check and go on later.

**What this is about:** what is new since your last check: past hours, perks and deals, Placement and Insights, the Excel import, Print Shows, Notes and Settings. Then
Narrator, larger display scaling and a real OneDrive. What you accepted for Stages 1 to 4 isn't repeated. Only made-up data, except where check 5 says so.

| | |
|---|---|
| The one file you need | `LOCAL-ONLY-RC19-Final-Check.zip` (test app, made-up data, helper, this list) |
| Settings → About this build shows | `0.1.0-rc.19-LOCALTEST.stage9d` (a longer code after it is normal) |
| What it is | An unsigned, local test build. Not a release |

## Before you start

1. Use the Windows test account from last time, **`PassdownStage5A`**. If it is gone: Windows Settings → Accounts → Other users → **Add account**, without a Microsoft
   account, with exactly that name. Never your everyday account; the helper refuses to run there.
2. Copy the ZIP to `C:\Users\Public\Downloads` and sign in to the test account. Right-click the ZIP → **Extract All**, and enter `C:\` as the place. `C:\PassdownRC19Final` must exist afterwards.
3. Open that folder and double-click **Start RC19 Check**. If Windows asks: **More info** → **Run anyway**. Press **Enter** to start the test app.
4. Settings → **About this build** must show the version above. If not, stop.
5. Don't install an update it offers. Maximized at 1920×1080 and 100% scaling, except in check 9.

**Stop and tell me** if text, a name or a price disappears or changes without asking, or the app doesn't open or close.

## The checks

| # | Do | You should see |
|---|---|---|
| 1 | **Did we close early?** In Calendar search `closed early`. Open December 27, December 24, then December 20. | The early closings from your sheet are listed (April 5 to August 21), with October 10, November 22 and December 27, all confirmed. December 23 and 24 say closed all day; December 24 was planned 12 PM – 8 PM. December 20 is made up: first until 8 PM, then until 5 PM, with the time the change was seen. It doesn't say when the park really closed. |
| 2 | **Past perks and deals.** In History open **Changed hours**, **Pass Perks** and **Deals**. In Deals search `renew`, `mug`, then `giraffe`. | Pass Perks are grouped by month, with the real ones of September, November and December too. Click a month: its perks close; click again: they open. `renew` finds December's "Renewal Special"; it says that it comes with the application. Bring-A-Friend and Park Ticket aren't in the list. "Made-up Mug Monday" shows $25.00 and before that $20.00, each with dates. "Made-up Family Bundle" says since when it is no longer listed. After an online check that can apply to both, because the park never had them. For `giraffe` it says that nothing recorded matches, and since when this computer has records. |
| 3 | **Placement for a day.** In Placement open tomorrow. Enter two names, change one, clear one. Go to another day and back. Then make the window as small as it goes. | The roster is beside the day and shows who isn't placed. Your entries are still there. In the small window nothing overlaps, and **Roster** opens the list. |
| 4 | **Insights.** Placement → **Insights** → People, and choose **This year**. Click a person, then look at **Locations**. | 30 days, 90 days, This year and All saved are side by side. The months of the person add up to "This year so far". You can tell quickly who is often in the same place. Matrix and Gaps are gone. |
| 5 | **Excel import.** Placement → Actions → **Import from Excel…** → `C:\PassdownRC19Final\Made-up placement.xlsx`. Read the preview, click **Import**, and open June 1, 2027. Then, if you want to: choose a copy of your own workbook, **only read the preview**, and click **Cancel**. | Every location has its columns, except Training: "Not found in this sheet". The column "Festival" is under Not imported. On June 1 opening and closing names are in the right places. For your own workbook: tell me which locations say "Not found in this sheet". Cancel saves nothing. |
| 6 | **Print Shows on paper.** In Passdown go to May 8, 2027 → Shows → **Print Shows** → **Print…**, on a real printer. Then look at May 9 without printing. | 16 made-up shows on one page, nothing cut off at the edges, readable at arm's length, and good enough for a photo with a phone. May 9 has too many shows; the window says so and uses two pages. |
| 7 | **Notes and a sync conflict.** Add an Operational Note, edit it and resolve it. Then click **To decide**, compare the May 3 versions, and choose **Keep This Device**. | The page is calm and easy to read. The comparison marks what is different. Afterwards "To decide" is gone. |
| 8 | **Narrator.** Press Ctrl+Windows+Enter. With Tab and Enter only: open Placement, go to a name field, then open History → Deals. Turn Narrator off with the same keys. | It says the name of each button and field, and which location and shift a field belongs to. You don't get stuck anywhere. |
| 9 | **Larger display.** Windows Settings → System → Display → Scale: 125%, then 150%. Each time open Dashboard, Passdown, Calendar, Placement, Insights, History and Settings, once in Light and once in Dark. Set it back to 100%. | Everything can be read and reached; nothing overlaps or is cut off. |
| 10 | **OneDrive with two computers.** See the steps below. | Both notes arrive, the conflict is asked about, and the made-up deals stay on the first computer. |

### Check 10, step by step

The way the app synchronizes is the same as in RC.18, which you tested. This only checks it together with the new screens. Use a test OneDrive, or a new empty folder `PassdownRC19Test` that nobody else uses; never your work folder.

1. On the first computer, in the helper: **o** (fresh data for OneDrive), then **Enter**. On the second computer unpack the same ZIP, sign in as **`PassdownStage5B`** (another name, so that the two differ), and do the same.
2. On both: Settings → Personal Sync → **Choose Folder…** → the OneDrive folder, and turn it on. First on the first computer; when OneDrive has finished there, on the second.
3. Add a note on each, click **Sync Now**, wait for OneDrive, and click it again. **Both notes are on both computers.**
4. Pause OneDrive on both. Change the text of the same note differently on each, and wait 10 seconds. Resume OneDrive and click **Sync Now** on both, one after the other. **"To decide" appears on at least one computer, and nothing was replaced without asking.** Choose one version.
5. On the second computer open History → Deals. **"Made-up Mug Monday" isn't there:** past deals stay on each computer.
6. Turn Personal Sync off on both.

**Report back:** "all fine", or the numbers that differed and what you saw. "Not tried" is a useful answer too.

## Afterwards

Close the app. Keep `C:\PassdownRC19Final` until I have looked at your answer. The helper deletes nothing; **f** in its window starts over with fresh data and moves the old
data to `C:\PassdownRC19Final\Aside`. If you copied your own workbook into the test account, remove that copy yourself.

---

# For the record

- Evidence before this: Stages 1 to 4 accepted overall ([plan](windows-validation-rc19-stages1-4.md)); two computers with OneDrive in RC.18's combined check ([plan](windows-validation-rc18.md)), overall. Since RC.18 only the Settings screen of the sync feature changed
- Not repeated: unsaved text, copying into Teams, Passdown printing, the way between message and Placement, updating
- Covered without Windows: the rules for changed hours and offers, interrupted writes, Insights numbers, import layouts, page fitting (automated tests); layouts in Light and Dark at two sizes (pictures on the Mac)
- Kit: `LOCAL-ONLY-RC19-Final-Check.zip`, SHA-256 `9c3fba5a54e870f249aae4697fa10f5e07a3df524cc04168947cdfc65eb725cd`. Tried on the Mac with the app's own code: other accounts refused, replaced data kept, the conflict waits, changed hours, perks and deals are found, the workbook gives ten locations and one column without a place, 16 shows make one page and 30 make two, the two OneDrive accounts have different identities. The helper's window and the OneDrive steps have not run on Windows yet
- Second kit, replaces the first (owner's request, 2026-12-31): `LOCAL-ONLY-RC19-Final-Check-2.zip`, SHA-256 `55cabf03d07a30e1d7e1d08ab751e5f24cd53cc9dfd22dd8d6010470bb87364f`. The same test app and data. The helper also accepts the Windows account the owner named, still only while that account has no data of the application that this test didn't make; for OneDrive it asks which of the two computers it is. Its self-check passed on the Mac
- Fifth kit, the current one (2026-12-31, hours the owner confirmed for August 2 and December 24): `LOCAL-ONLY-RC19-Final-Check-5.zip`, SHA-256 `4e8be9021013d034241921bfced4b8822fce7c17a58330a77573071ca380c8f1`. Test app in it: SHA-256 `266a3039933e969a8e18dd1872339a8554ea562ef1d85d2a05d9e93524353fb8`, 311 files, built from `feature/rc19-stage1-shared-look` at `0ea1cbe`; content validation, the real-ZIP test and the kit's self-check on the Mac passed
- Fourth kit (2026-12-31, months that open and close, more perks and deals): `LOCAL-ONLY-RC19-Final-Check-4.zip`, SHA-256 `4654b4367948b643010a64c6acb723452567d29027576200e1d6872a8df82322`. Test app in it: SHA-256 `adfdecb88468680d5e3c5efe96223316d05b5061b60cfc745a77356a4978e342`, 311 files, built from `feature/rc19-stage1-shared-look` at `76a9cb5`; content validation, the real-ZIP test and the kit's self-check on the Mac passed
- Third kit, replaced the first two (2026-12-31, with the owner's follow-ups): `LOCAL-ONLY-RC19-Final-Check-3.zip`, SHA-256 `acdcfca8843cda41ae3602e89867b705cb39acf63aa904b31fd9b9709b9951f3`. Test app in it: SHA-256 `9be1e408ca85436a32e0f9da723cd8b02b1467d2f65a516c99c564b83efa5ef6`, 311 files, built from `feature/rc19-stage1-shared-look` at `0639420`; content validation and the real-ZIP test passed. Its self-check passed on the Mac. The check that a second computer has no past deals proved nothing in the first two kits, because the checking tool stopped before the deals; corrected, and it now has to read to the end
- Test app in the first two kits: SHA-256 `3f325a511a783193b47939a9f3d8291e1af529b4693cd76ef10e1b7e250751fe`, 311 files, built from `feature/rc19-stage1-shared-look` at `8c5ef7f`; content validation and the real-ZIP test passed. Later commits change only this document
- Results: owner, 2026-12-31, after the fifth kit was handed over: "All fine". No result per check, Windows version, printer, scaling, Narrator or OneDrive detail was reported, so none is claimed
