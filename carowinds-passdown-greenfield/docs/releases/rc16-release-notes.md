# RC.16 GitHub release notes (draft)

Draft body of the GitHub prerelease **"Carowinds Operations v0.1.0-rc.16"** (tag `v0.1.0-rc.16`, prerelease, not
latest). Same format as the published RC.15 body. **Not posted; publication is not authorized.** Prepared in the RC.16
release preparation (`docs/releases/rc16-release-preparation.md`). Re-check the hash and test-count lines against the
final release gates before posting. The body to post is everything below the line.

---

# Carowinds Operations RC.16

RC.16 adds Admissions Placement, a Morning Message for team leads and guest-friendly show printing, restores Season Pass
prices after the official page changed, and makes a few screens clearer. Official Carowinds sources, pricing rules, the
database and the Personal Sync format are unchanged.

## Admissions Placement

- **Placement** is a new section after Passdown. Plan who opens and closes each Admissions location, and the
  Breaker / Float slots, in a **Day** view, a Monday–Sunday **Week** grid, or a month **Overview** of which dates are
  not started, saved or closed.
- Park hours come from the app's saved official data. Moving between dates and views never goes online and never
  changes the Passdown date.
- Each location can follow the park's operating days, selected weekdays or a season, or be set open or closed for one
  date or a date range. Names on a location that is closed for the day are flagged ("Closed · assigned"); the app never
  assigns anyone automatically.
- **Settings › Admissions Roster** keeps Supervisor & Above and Team Leads. Names are suggested from the roster while you
  type, Admissions One accepts only active Supervisor & Above members, and a roster panel in Day view shows where each
  person is placed.
- Copy from previous date, Copy week to next week, and Import from Excel (reads the Admissions workbook without changing
  it and fills only dates with no placement).
- **Copy Picture** puts a picture of the day's placement on the clipboard for Teams.
- Placements and the roster are saved on this computer only; they are not shared through Personal Sync and are never
  printed on the Passdown.

## Morning Message

- Associate Passdown › Actions › **Morning Message…** builds the daily team-lead message for the open date: operations
  times, a short NWS weather line, the placement picture, the Daily Admission and Fast Lane prices chosen for the PDF, a
  break plan, reminders and OD Notes.
- **Copy Formatted** keeps bold labels, headings and bullets when pasted into Teams; **Copy Plain Text** copies the words
  only (without the picture). The app never posts to Teams.
- Message-only text is saved on this computer per date and is not synchronized. The retired Morning Message Builder and
  its sync folder are not used.

## Print Shows

- **Print Shows** on the Passdown's Shows page previews, prints or saves a guest-facing show schedule for the open date —
  show names, venues and every start time — from the verified official schedule only. It does not print the Passdown,
  prices, notes or staffing. A date without a verified schedule says why and offers nothing to print.

## Season Pass Pricing

- The official Memberships & Season Passes page renamed its pass options, so Silver, Gold and Prestige Season Passes had
  stopped updating and could disappear from Products & Pricing and the Passdown. They are read correctly again and come
  back, with their price history, after the next check.
- Gold and Prestige renewal prices are checked on the official Six Flags checkout (one small request per pass; no cart
  or sign-in). If that check fails, the last verified renewal price is kept and the app says so. Renewals are not
  printed on the Passdown.
- Season Passes stay separate from monthly Memberships, and new-purchase prices stay separate from renewals.

## Clearer Screens

- Overview › Include in Passdown says how many shows and Season Pass prices will print, or why none will; the Shows page
  says the same.
- The Dashboard shows the Daily Feature's math formatted, as in the PDF.
- Copy and print problems in Placement and the Morning Message use the same error colour as Passdown.

## Compatibility

- No database change from RC.11 through RC.15 (schema 18). Personal Sync format unchanged — still update every computer
  that shares a sync folder.
- Existing drafts, Notes, Price History, display-price overrides, Personal Sync settings, finalized History PDFs, PDF
  styles, weather settings and appearance settings remain compatible.
- Placement, the roster and Morning Message text use new files on each computer. They are not shared through Personal
  Sync and are not stored in drafts, the database or finalized History.

## Known limitations

- Placement, the roster and Morning Message text are per computer: another computer does not see them.
- Copy Picture and Copy Formatted are made for pasting into Microsoft Teams; other apps may paste them differently.
- The Silver Pass promotion on the official page is not shown; only each pass's own published price is used.
- Printed output is still a high-resolution image of each page (unchanged since RC.12).
- An installation of a LOCALTEST pre-release test build will not be offered RC.16 in-app; extract the ZIP instead.

## Install / update

- **From RC.15 (or RC.14 / RC.13 / RC.12 / RC.11):** Settings → Application Updates → Check for Updates → Install
  Update → Restart and Install. The updater checks the signature and every file, and backs up the database first.
- **By hand:** download `Carowinds-Operations-0.1.0-rc.16-win-x64.zip`, extract to a new folder and run
  `Carowinds.Passdown.Desktop.exe`. Windows 11 x64; nothing else to install.
- SHA-256 (ZIP): `e866bec8d4654e9e9a353eb9cbd45c7dc7d00263bdceccf62a3c55381b0020eb`
- The `.update.json` / `.update.json.sig` files are the signed update manifest used by the in-app updater.

## Verification

- Automated: 7,024 deterministic tests passed, 0 skipped; clean Release build, 0 warnings.
- Windows: the RC.16 features were accepted by the product owner on Windows in local test builds (overall acceptance).
  The RC.15 → RC.16 in-app update has not been run yet; it needs the published release assets and is checked right
  after publication.

Source commit: `50b908d`. Prerelease, Windows x64 portable.
