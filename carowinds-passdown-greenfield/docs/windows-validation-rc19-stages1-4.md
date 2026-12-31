# Windows check: RC.19 Stages 1 to 4

Status: **prepared, not run.** 10 checks, about 45 minutes. You can stop after any check and go on later.

**What this is about:** the new look, the new Passdown and Dashboard, the way between the Morning Message and Placement, and the questions about unsaved text, for the
first time on real Windows. Only made-up data.

| | |
|---|---|
| The one file you need | `LOCAL-ONLY-RC19-Stages1-4-Check.zip` (test app, made-up data, helper, this list) |
| Settings → About this build shows | `0.1.0-rc.19-LOCALTEST.stages1-4` (a longer code after it is normal) |
| What it is | An unsigned, local test build. Not a release |

## Before you start

1. Use one of the Windows test accounts from the RC.18 check, **`PassdownStage5A`** or **`PassdownStage5B`**. If they are gone: Windows Settings → Accounts → Other users →
   **Add account**, without a Microsoft account, with exactly that name. Never your everyday account; the helper refuses to run there.
2. Copy the ZIP there, right-click → **Extract All**, and enter `C:\` as the place. `C:\PassdownRC19` must exist afterwards.
3. Open that folder and double-click **Start RC19 Check**. If Windows asks: **More info** → **Run anyway**. Press **Enter** to start the test app.
4. Settings → **About this build** must show the version above. If not, stop.
5. Don't install an update it offers. Keep the window maximized at 1920×1080 and 100% scaling, except in check 9.
6. If the park is closed today: Passdown → Hours → **Manual**, `10:00 AM` to `8:00 PM`. This is only in the test data.

**Stop and tell me** if text, a name or a price disappears or changes without asking, or the app doesn't open or close.

## The checks

| # | Do | You should see |
|---|---|---|
| 1 | **Dashboard.** Look at it for a moment. Open Placement, Morning Message and Passdown from "Today's work", and come back each time. | Park hours stand out. Each line says where it stands; Placement still needs Toll Plaza. One button is blue. Every button opens today. |
| 2 | **Someone calls off.** In Passdown go to tomorrow. Open Morning Message, type a reminder, and click **Edit placement**. Change a name, then click **Back to Morning Message**. | Placement opens tomorrow. Back in the message: still tomorrow, the new name is in the picture, and your reminder is there. |
| 3 | **Teams.** Click **Copy Formatted** and paste into a Teams chat with yourself, without sending it to anyone else. Then change a reminder. | Bold text, colours and the placement picture as before. Afterwards the page says "Copied …, changed since". |
| 4 | **Unsaved text.** In Passdown → Products click a price and type `12.3`. Click Calendar. Choose **Keep editing**, click Calendar again and choose **Don't save**. Do the same with a new Operational Note, and choose **Save** there. | It asks each time and shows what you typed. Keep editing leaves everything as it was. The note is saved. |
| 5 | **Closing.** Type `9:4` as another North Gate time and close the app. Change it to `9:45 A` and close again. Then close once more. | It stays open and warns the first two times. The third time it closes. |
| 6 | **Passdown and printing.** Go through its four tabs, change something, and look at the preview. Then **Print** one page on a real printer or Microsoft Print to PDF. | Easy to read and to find. The preview follows your change with its buttons on one line. The printed page matches it. |
| 7 | **Sync conflict.** Click **To decide** in the sidebar, from any page. Review the May 3 conflict and choose **Keep This Device**. | One click leads there. Both texts are shown. After the choice "To decide" is gone. |
| 8 | **Light and Dark.** Settings → Appearance: switch, and look at Dashboard, Passdown, Morning Message, Placement and Calendar in each. | Everything is easy to read, also the hints in empty fields. |
| 9 | **Small window.** Make the window as small as it goes and open the same five pages. Then maximize it. | Nothing important is cut off or out of reach. Known already: in Placement the link "Edit hours in Passdown…" touches the Day button, and some Calendar text is shortened. |
| 10 | **Keyboard.** Without the mouse: Tab to Placement in the sidebar, Enter, change a name, and go back to the Dashboard. | You always see where you are, and the order makes sense. |

**Report back:** "all fine", or the numbers that differed and what you saw. "Not tried" is a useful answer too. Your opinion of the look is welcome as well.

## Afterwards

Close the app. Keep `C:\PassdownRC19` until I have looked at your answer. The helper deletes nothing; **f** in its window starts over with fresh data and moves the old
data to `C:\PassdownRC19\Aside`.

---

# For the record

- Package: identity is recorded here once it is built
- Results: none reported yet
- Covered without Windows: dates, saving failures, the round trip, copied text and closing (`Rc19DashboardWorkTests`, `Rc19UnsavedTextTests`), layout at five sizes
  (`Phase15ERealWindowLayoutTests`), pictures on the Mac in Light and Dark
- Not covered: Narrator, 125% and 150% scaling, a real OneDrive. They belong to the full check after Stage 9. The sync code itself has not changed since RC.18
