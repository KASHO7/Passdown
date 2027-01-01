Carowinds Operations
====================

What this is
-------------
A portable Windows app. No installer, no admin rights, nothing else to install —
.NET is already bundled inside this folder.

Requirements
------------
Windows 11, 64-bit.

Getting started
----------------
1. Extract the ZIP file anywhere you like (Desktop, Documents, a USB drive — anywhere
   you can write files).
2. Open the extracted folder.
3. Double-click Carowinds.Passdown.Desktop.exe to launch the app.

That's it — no setup screen, no sign-in, no separate download.

The Dashboard
--------------
The app opens on the Dashboard — a one-screen summary of today's park status,
passdown status, and data freshness, built from what's already saved on your
computer (it loads instantly and never needs the internet on its own). The
navigation on the left of the window opens Dashboard, Calendar, Passdown,
Placement, Morning Message, Operational Notes, History and Settings. "Today's
work" shows where today's Placement, Morning Message and Passdown stand and opens
them. "Check
Online" on the Dashboard explicitly contacts the official Carowinds sources, the
same as Actions → "Check Online" on the Passdown screen. The Dashboard also
summarizes active Operational Notes — see "Operational Notes" below.

Operations Calendar
---------------------
"Calendar" in the navigation on the left opens the Operations Calendar — a
month-grid view for planning and jumping to a specific date, built entirely from
what's already saved on your computer (it never needs the internet on its own, and
selecting a date or changing months never changes any saved data). Each day cell
shows a compact summary: park hours (or Closed/Custom Hours/Private Buyout/Not
Published/Unavailable), changed hours such as an early closing, and a count of
relevant Operational Notes. The search finds a date, a change of hours, a perk or a
deal in what this computer has saved. Use the previous/next month arrows, "Today"
and the previous/next day arrows to move around, then "Open Passdown", "View
Finalized History" (once that date is finalized), or "Open Operational Notes" to
jump to the matching screen for the selected date.

Operational Notes
-------------------
"Operational Notes" in the navigation on the left opens the Operational Notes
screen. This is where a supervisor manages notes that can span multiple days —
for example, "South Gate scanner #3 out of service" for the length of a repair
window — separately from any single day's Associate passdown. Create, edit, and
resolve notes here; filter by lifecycle (Active/Upcoming/Expired/Resolved),
category, and priority.

Persistent Operational Notes are never automatically added to a daily passdown.
On the Passdown screen's Notes tab, relevant persistent notes appear as
available suggestions for the selected date; a supervisor explicitly adds the ones
that belong in that day's passdown. Once added, the included copy is frozen — if
the original note is edited afterward, the passdown keeps showing what was
selected, with a "source has changed" indicator and an explicit "Replace with
Current Version" button if you want to pull in the update. Removing a note from a
passdown does not delete or resolve the original persistent note.

Where your data is stored
--------------------------
Everything you enter (drafts, cached park data) is stored on your own computer at:

    %LOCALAPPDATA%\Carowinds Passdown

This is a per-user folder outside the app folder you extracted. It is created the
first time you run the app.

Logs live at:

    %LOCALAPPDATA%\Carowinds Passdown\logs

New to testing this app? See TESTER-GUIDE.txt in this same folder for a short
step-by-step walkthrough.

Before upgrading from an older version
---------------------------------------
- Close the app and make a backup with "Back Up Operational Data.cmd" first (see
  "Backing up and restoring your data" below). Newer versions add data that older
  versions do not understand, so going back to an older version is not guaranteed
  to be safe.
- Coming from rc.17 or older: that version does not contain the backup helpers.
  Extract this version's ZIP into a separate, new folder first, start the backup from
  that folder, and test it there with "Restore Operational Data.cmd". Do not open
  the app in the new folder yet. Only then update your existing installation.
- Personal Sync users: upgrade EVERY computer that shares the sync folder before
  selecting any Shows. An older version that edits and saves a passdown drops its
  show selections.
- Settings → About this build shows the version and the folder the app is running
  from, so you can confirm you opened the copy you meant to. Its "What's New"
  button shows this version's notes, even offline.

Backing up and restoring your data
-----------------------------------
"Back Up Operational Data.cmd" copies everything the app keeps on this computer
(passdowns, History with its PDFs, notes, Placement, Morning Message, settings) to
a separate drive and checks every file and the database there. The app must be
closed. Only "RESULT: OK - complete and checked" is a backup; a folder that begins
with INCOMPLETE is not.

- When: every week, before every update, and after important changes.
- Where: a USB drive used only for this, encrypted with BitLocker, kept away from
  the computer. Encrypting a drive needs Windows Pro; every Windows edition can
  unlock and use it. Keep the recovery key on paper or in a password manager,
  never on the drive itself. Without the key the backups can't be read.
- Keep: eight weekly backups and one per month for twelve months. Nothing is ever
  removed by itself; delete old ones yourself.

"Restore Operational Data.cmd" can test a backup (it copies it to a new folder and
checks it; the app's data is not touched) or restore it for the app. It checks the
whole backup first, sets the present data aside and never deletes it.
- Same computer: restore, open the app, and choose Sync Now if you use Personal
  Sync.
- Replacement: restore, choose the sync folder again, and never use the app on the
  old computer again. The new one takes over its identity.
- Additional computer: do NOT restore. Install the app and switch on Personal Sync.
Everything changed after the backup is missing, except what was already sent
through Personal Sync. Once a day has ended since the backup, open it only with
rc.18 or newer: older versions could finalize past days again from an unfinished
text. For the same reason never put a copied data folder back by hand. If Personal
Sync is off in the backup, past days are finalized from it as it is.

Updates
--------
From version 0.1.0-rc.8 on, Settings → Application Updates can check for newer
approved versions. Nothing is downloaded or installed until you choose "Install
Update" and then "Restart and Install"; each update's signature is checked first.
Versions before rc.8 cannot update themselves, so rc.8 is installed by extracting
this ZIP by hand. In-app updating needs this extracted folder (not the single
.exe) in a place you can write to, such as Documents or Desktop.

Database upgrade (rc.9)
------------------------
Version 0.1.0-rc.9 changes the format of the local database the first time it
starts. Before it does, it writes a checked copy of the database to the
"backups" folder inside %LOCALAPPDATA%\Carowinds Passdown (backups are never
deleted automatically). rc.8 and older cannot open the upgraded database, so
going back means restoring a backup — see backups\README.txt. Make your own
backup before upgrading ("Back Up Operational Data.cmd"), and upgrade every
computer that shares a Personal Sync folder.

Version 0.1.0-rc.10 uses the same database format as rc.9.

Database upgrade (rc.11)
-------------------------
Version 0.1.0-rc.11 changes the database format again the first time it starts:
it adds one table for official reference pages (event schedule and deals) and
changes nothing you saved. As with rc.9, it first writes a checked copy of the
database to the "backups" folder, and an in-app update also makes a backup
before it replaces any program file. rc.10 and older cannot open the upgraded
database, so going back means restoring a backup — see backups\README.txt.
Upgrade every computer that shares a Personal Sync folder. Upgrading straight
from rc.8 or older performs both upgrades, each with its own backup.

Version 0.1.0-rc.12 uses the same database format as rc.11: upgrading from rc.11
changes nothing in the database. Upgrading from rc.10 or older performs the
rc.11 upgrade described above.

Version 0.1.0-rc.13 also uses the rc.11 database format: upgrading from rc.11 or
rc.12 changes nothing in the database. Upgrading from rc.10 or older performs the
rc.11 upgrade described above.

Version 0.1.0-rc.14 also uses the rc.11 database format: upgrading from rc.11,
rc.12 or rc.13 changes nothing in the database. Upgrading from rc.10 or older
performs the rc.11 upgrade described above.

Version 0.1.0-rc.15 also uses the rc.11 database format: upgrading from rc.11,
rc.12, rc.13 or rc.14 changes nothing in the database. Upgrading from rc.10 or
older performs the rc.11 upgrade described above. Weather (new in rc.15) is kept
in this computer's local data folder only: it is not synchronized and is not
added to drafts or History.

Version 0.1.0-rc.16 also uses the rc.11 database format: upgrading from rc.11,
rc.12, rc.13, rc.14 or rc.15 changes nothing in the database. Upgrading from
rc.10 or older performs the rc.11 upgrade described above. Admissions Placement,
the Admissions Roster and the Morning Message (new in rc.16) save their own files
in this computer's local data folder only: they are not synchronized and are not
added to drafts, PDFs or History.

Version 0.1.0-rc.17 also uses the rc.11 database format: upgrading from rc.11
through rc.16 changes nothing in the database. Upgrading from rc.10 or older
performs the rc.11 upgrade described above. Update every computer that uses
Personal Sync: a computer that still runs an older version keeps the problems
corrected in rc.17.

Database upgrade (rc.18)
-------------------------
Version 0.1.0-rc.18 changes the database format again the first time it starts:
it adds one table for finalized versions of other computers and changes nothing
you saved. It first writes a checked copy of the database to the "backups"
folder. rc.17 and older cannot open the upgraded database, so going back means
restoring a backup, and everything changed after that backup is then missing.

Before updating from rc.17 or older, on every computer:
1. Extract the new ZIP into a separate, new folder. Do not open the app there.
2. Close the app. In the new folder double-click "Back Up Operational Data.cmd"
   and wait for "RESULT: OK - complete and checked".
3. Test that backup with "Restore Operational Data.cmd" in the same folder.
4. Open your existing installation, save everything and close open editors. Then
   update it and leave the app alone meanwhile: rc.17 can't protect unsaved text
   during this one update.
Update all computers that share a sync folder together. Computers with different
versions may lose each other's changes.

Version 0.1.0-rc.19 uses the same database format as rc.18: upgrading from rc.18
changes nothing in the database. Upgrading from rc.17 or older performs the rc.18
upgrade described above. The record of changed park hours, Pass Perks and deals
(new in rc.19) is kept in this computer's database only: it is not synchronized
and is not added to drafts or PDFs. Going back to rc.18 is not recommended: it can
drop the new details of perks and deals, and those not seen for 400 days.

If an update is interrupted
----------------------------
If an update was interrupted and the app no longer starts, download the complete
ZIP of the version you were installing, or a newer one, from the official release
page and extract it into a new folder. Do not start the app from the old folder
again. Open the app from the new folder and check that your records and settings
are there. If you used automatic refresh, double-click "Enable Automatic
Refresh.cmd" in the new folder. Do not delete the data folder named above. If
records are missing or the app still does not start, ask whoever supports this app
before you continue.

Passdown History
-----------------
"History" in the navigation on the left opens Passdown History. Each
day's passdown finalizes automatically the morning after it happens (after 6:00 AM
the following day) and is stored exactly as associates saw it, including the exact
PDF — nothing in History can be edited or deleted, and nothing is ever regenerated.
Use it to look up or re-print an exact past passdown at any time.

Beside the passdowns, "Changed hours", "Pass Perks" and "Deals" show what this
computer saw on the official website, and a few entries of 2026 that come with the
app and say so. Search works offline. These records are not part of any finalized
passdown.

Something not working?
------------------------
Open Settings inside the app, click "Export Diagnostics…" (under Diagnostics) and save
the resulting ZIP file. It contains version/health information and recent activity logs
only — never your drafts, notes, or saved database — and is the fastest way to get
help from whoever supports this app.

Automatic daily refresh (optional)
------------------------------------
The app refreshes park data automatically whenever it's open. If you'd also like it
to refresh once a day even when the app isn't running, double-click:

    Enable Automatic Refresh.cmd

Extracting the ZIP does NOT set this up automatically — it's opt-in. Double-clicking
this file sets it up for THIS extracted copy of the app; nothing to type, no
PowerShell window to configure. A window will briefly open, show whether it worked,
and wait for you to press a key before closing.

To turn it back off later, double-click:

    Disable Automatic Refresh.cmd

No admin rights are needed for either one, and neither changes any Windows security
setting on your computer — see "How the setup helpers work" below if you're curious.

Moving this folder
-------------------
If you move or copy this extracted folder somewhere else (a different drive, a new
USB stick, etc.) and you had automatic refresh enabled, double-click
"Enable Automatic Refresh.cmd" again from the new location. It safely replaces the
old schedule with one that points at the new location — you don't need to disable
the old one first.

Removing the app
-----------------
1. If you enabled automatic refresh, double-click "Disable Automatic Refresh.cmd"
   first (safe to run even if you're not sure it's enabled).
2. Close the app if it's open.
3. Delete the extracted folder. There is no separate uninstaller.

Deleting the folder does NOT delete your data — your drafts and cached park data
stay at %LOCALAPPDATA%\Carowinds Passdown until you delete that folder yourself. If
you also want to remove your saved data, delete that folder too. Deleting the app
folder by itself does not remove a scheduled refresh you set up — disable it first
as described above.

How the setup helpers work
-----------------------------
"Enable Automatic Refresh.cmd" and "Disable Automatic Refresh.cmd" are the
nontechnical entry points; behind the scenes they call the scripts in the "tools"
folder (tools\Install-ScheduledRefresh.ps1 / tools\Uninstall-ScheduledRefresh.ps1),
using the exact folder you extracted — you never need to type a file path. If your
copy of Windows normally blocks PowerShell scripts from running, these helpers avoid
that prompt for themselves only, for this one action; they do not change any
script-running setting on your computer, permanently or otherwise. If you prefer to
run the underlying scripts directly, they're still there in "tools" and accept the
same options as before.
