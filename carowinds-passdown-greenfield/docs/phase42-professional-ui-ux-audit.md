# Phase 42 — Independent professional UI/UX and accessibility audit

Status: **assessment only**. No production source, XAML, style, view model, PDF template, schema, sync format,
retrieval, version or package was changed. Awaiting owner review before any design change, push, merge or RC.16
release preparation.

**Record note (added 2026-12-11 when this audit was committed in the RC.16 housekeeping; findings below are unchanged):**
this is the audit as written against the baseline below. It was **not** repeated after Phase 42A, which later implemented
UX-01, UX-02, UX-03 and UX-05 ([phase42a-focused-ux-corrections.md](phase42a-focused-ux-corrections.md)); the other
recommendations remain proposals, not approved work. All evidence is macOS headless — no Windows inspection. The
screenshots and geometry reports under `artifacts/review/phase42-ui-audit/` are ignored local files and are not in the
repository. `docs/phase38a-github-repository-file-audit.md`, mentioned below as staged, is now an untracked local file.
Windows acceptance of later builds is recorded in [rc16-development-closeout.md](rc16-development-closeout.md).

| | |
|---|---|
| Branch | `feature/admissions-placement` |
| Reviewed source baseline | `8a8ecc2` (2026-12-11 18:17 ET) **plus the uncommitted Phase 41B working-tree changes** (Season Pass named options / checkout renewals). Screenshots render that working tree. |
| Source `<Version>` | `0.1.0-rc.15` (unchanged); RC.16 not built, tagged or published |
| Latest published release | `v0.1.0-rc.15` (prerelease, 2026-11-28) |
| Dirty-tree caveats | `docs/phase38a-github-repository-file-audit.md` was staged before this phase and was left exactly as found. Phase 41B files are modified/untracked and were not touched. |
| Authorization | Owner brief "Carowinds Operations — Phase 42, Independent Professional UI/UX and Accessibility Audit" (2026-12-11) |
| Evidence host | macOS (Apple Silicon), .NET SDK 10.0.400, Avalonia headless Skia renders. **No Windows inspection was performed.** |
| Database schema / sync formats | Unchanged (SQLite schema 18, sync envelope 1, draft payload 4, finalized snapshot 2) |

---

## 1. Executive summary

Carowinds Operations is a mature, restrained and largely coherent operations tool. Its strongest qualities are honest
data provenance (every official value says where it came from, when it was verified, and what happens when a check
fails), clear save-state feedback, strong colour contrast in both themes, and careful accessible naming. The new Print
Shows dialog and the Placement Day editor are among the best-designed screens in the application.

The remaining friction is not visual polish so much as **workflow legibility**:

1. **What will actually print on the Passdown is decided in three places** (Overview → Include in Passdown, Products
   & Pricing rows, Shows rows) plus hidden eligibility rules, and nothing summarizes the outcome. The Shows page says
   "Selected shows print on the Passdown." even when zero shows are selected or none are eligible. This is the same
   confusion the owner hit on Windows during Phase 41A (§12 of that record). **P1 (UX clarity, not a code defect).**
2. **Placement Week at a common laptop width (1280 px) shows Monday–Thursday and part of Friday**; the weekend —
   typically the busiest operating days — needs horizontal scrolling, and most names are truncated.
3. **Several entry points live in only one place**: Print Shows only in Passdown → Shows; the Morning Message only in
   Passdown → Actions; the roster only in Settings. A new supervisor will not find them without being shown.
4. **Small consistency gaps accumulated across phases**: four different date-navigation controls, three page-header
   patterns, about 150 hard-coded font sizes beside the token scale, and an error text style that exists only inside
   the Passdown view (so Placement and Morning Message error messages are not styled as errors — a confirmed defect,
   low severity).
5. **One information defect on the Dashboard**: the Daily Feature shows raw math markup (`\(325\) ft … \sqrt{\frac{2h}{g}}`)
   while the Passdown editor and PDF render it properly.

**No P0 issue was found.** One P1 (inclusion clarity, finding UX-01) is recorded; it is a long-standing UX gap rather than an
RC.16 regression and is a small, low-risk change. **RC.16 appears suitable to ship with the current UI**, subject to
the outstanding Windows acceptance items that already exist for 40D/40E/41A/41B, provided the owner accepts UX-01 as a
known limitation or approves its quick fix first (§20).

---

## 2. Source and version baseline

- `git rev-parse HEAD` → `8a8ecc24b7c1f91661783e7f3c2f2f67c37b2a7d` on `feature/admissions-placement`.
- Index: only `docs/phase38a-github-repository-file-audit.md` staged (pre-existing; untouched).
- Working tree: Phase 41B modifications (spec, architecture, retrieval sources, tests, fixtures) — uncommitted, not
  this phase's work, preserved.
- Windows acceptance status as recorded in the repository (verified against the phase records, not assumed):

| Feature | Record | Recorded status | Brief's statement |
|---|---|---|---|
| Phase 40D roster / Week / performance | `docs/phase40d-placement-roster-week-performance.md` §13 | "Windows checklist (pending — owner)" | Owner-accepted on Windows |
| Phase 40E placement picture | `docs/phase40e-placement-picture-redesign.md` §7 | "pending — owner"; 41A record calls `841f0de` "owner-accepted on Windows per the Phase 41A brief" | Owner-accepted on Windows |
| Phase 41A Print Shows | `docs/phase41a-guest-shows-printing.md` | "awaiting owner Windows acceptance"; owner re-check §12 investigated, no defect | Automated coverage only — no explicit full acceptance |
| Phase 41B2 Season Pass named options | `docs/phase41b-season-pass-named-options.md` | "awaiting owner Windows acceptance" | Owner-accepted on Windows |

  The 40D, 40E and 41B records have not been updated with the owner acceptance the brief reports. This audit does not
  edit them (out of scope); the coordinating session should record the acceptance in those records with its date.

---

## 3. Evidence collection method

| Source | What was done |
|---|---|
| Rendered screens | `tools/visual-fixtures` (Phase 22F harness, real views + Ui.Tests fakes, synthetic data only), Release build, **one process per scenario** (Phase 35G memory guidance; Phase 36B limits respected: ≤ 48 captures and 3 GB working set per process). 1280×860 Light and Dark for 46 scenarios, plus 960×640 for five. Every image cited below was opened and inspected. |
| XAML / view models | `MainWindow`, `DashboardView`, `OperationsCalendarView`, `AssociateView`, `PlacementView`, `GuestShowsPrintView`, `MorningMessageView`, `PersonalSyncSettingsView`, `PassdownTokens`, `PassdownStyles`; `AssociateViewModel`, `ProductRowViewModel`, `PlacementRowViewModels`, `PlacementViewModel` (targeted reads). |
| Accessibility | Source inspection of `AutomationProperties.Name/HelpText/LiveSetting`, focus restoration code-behind, key bindings; WCAG 2.x contrast ratios computed from the actual theme token colours (§9.2). |
| Performance | Existing measured records only (Phase 34B2, 40D). No new measurements were taken; none are claimed. |
| Specification | `AGENT_BUILD_SPEC.md` §4, §8, §10.2, §12–12.1, §15.5–15.6, §18, §21, §24A (Day view). |

**Labelling.** All screenshots are **Mac headless Avalonia renders (Skia), not Windows**. Fonts, DPI, ClearType, native
title bar and print dialogs differ on Windows. Fixture data is synthetic: every show and person name begins with
"Synthetic", which adds ten characters and exaggerates truncation compared with typical real names (noted where it
matters).

**Not performed:** Windows rendering, Windows scaling (125/150/200 %), Narrator, real keyboard traversal on a desktop
session, physical printing, timed usability sessions with real users. No user research, timings or accessibility
certification are claimed.

---

## 4. Screenshot inventory

Location: `artifacts/review/phase42-ui-audit/screens/` (ignored by `/artifacts/`; not committed). File names are
`<filter>-<scenario>-<Light|Dark>-<size>.png` (216 PNG files; narrow captures are prefixed `narrow-`). Geometry
reports (`*-geometry.txt`) sit beside them. They recorded **no horizontal overflow and no buttons past the right edge
in any Dashboard, Calendar, Passdown, document, Settings or History scenario**. Placement is the exception:

| Scenario | Horizontal overflow recorded | Interpretation |
|---|---|---|
| `P40-Week*` | Week header and body scroll by **542 px** at 1280×860 and **710 px** at 960×640; Fri–Sun date headers and their cell menus are reported past the right edge | Expected for the scrolling grid, but it quantifies UX-04: about three days are off-screen at 1280 px |
| `P40C-Day*`, `P40D-Day*` | An inner `PART_ScrollViewer` by 14 px (1280), 51 px (960), 80 px with the roster panel open | Most likely the text box of the clipped multi-name entry ("Synthetic Carter/Synthetic Kim"); consistent with UX-18, not a page-layout overflow |

| Area | Scenarios (1280×860, Light + Dark unless noted) |
|---|---|
| Dashboard | `Dashboard35E-Typical`, `-TypicalEnd`, `-Stale`, `-NothingYet`; `Dashboard37C-Alerts`, `-Unavailable`; narrow `Dashboard35E-Typical` 960×640 |
| Calendar | `Calendar37D-Today`, `-TodayHourly`; `Calendar-Busy`, `-BusyExpanded`, `-NotPublished`, `-Historical`, `-PassPerks`, `-PassPerksGrid`, `-PassPerksMonthLong`, `-PassPerksOff` |
| Passdown | `Associate-Overview`, `Associate-PassdownChoices` (+960×640), `Associate-ShowsPage`, `Associate-ShowsPage-Off`, `Associate-Memberships`, `Associate-Products-Scroll1400`, `P35C-Products`, `-Collapsed`, `-PreviewHidden`, `Associate-SaveFailed`, `Popup-Actions` |
| Documents | `Preview-Modern`, `Preview-Compact`; `P41A-ShowsPage`, `P41A-PrintShows` (+960×640), `-Busy`, `-Closed`, `-Stale` |
| Placement | `P40C-Day`, `-DayPreview`, `-DayClosedFilter`, `-DayRange`; `P40-Week`, `-Week-Empty`, `-Week-Duplicate` (+960×640 Week and Day); `P40D-RosterPanel*`, `P40D-DaySuggestions`, `-DaySuggestionsA1`, `P40D-DayNotAllowed`; `P40C-Overview*`; `P40-Locations`; `P40-MorningMessage` |
| Administration | `P40D-Roster*`, `P35F-Settings`, `-Defaults`, `-Sync`, `-SyncError`, `-About`; `P35F-History*`, `History-Empty` |
| Shell / a11y | `Shell-Collapsed-Dashboard`, `Shell-FocusNavigation`, `Workspace-FocusedTab`, `Settings-AnimationsWindowsReduced` |

**Capture caveats.** (a) In fixtures built without a placement store the sidebar has no Placement item (`MainWindow.axaml`
binds it to `HasPlacement`); this is a fixture property, not a product defect. (b) Fixture fakes are independent, so a
few screens combine states that cannot co-occur in production (e.g. `Dashboard35E-NothingYet` shows "Hours not checked
yet" above an Official Data panel that says "Last verified Oct 17 at 6:05 AM"); such combinations are not reported as
findings. (c) The Windows print dialog, Save dialogs and clipboard cannot be rendered headlessly.

---

## 5. Application strengths (preserve)

1. **Honest provenance language everywhere.** "Verified · Last checked Oct 17 at 6:05 AM ET", "Stale — showing the last
   verified price", "latest check failed", "Using information from Oct 15 … may be out of date" (Dashboard, Calendar,
   Products, Shows, Print Shows). Status is always in words, never colour alone. (`Dashboard35E-Stale`, `P35C-Products-PreviewHidden`, `P41A-PrintShows-Stale`.)
2. **Save state is visible and recoverable.** The toolbar chip moves through "Not saved yet" → "Saved on this computer at
   9:02 PM ET", and a failure shows a red "Save failed — changes not saved" chip with **Retry Save** (`Associate-SaveFailed`).
3. **Print Shows is a model dialog.** Real preview of the actual document, page count and paper size, Print… as the
   primary action, honest disabled state with the reason ("The park is closed on … There is no show schedule to print"),
   an in-app caution that is never printed, focus moved in and restored on close (`GuestShowsPrintView.axaml.cs`).
4. **Theme tokens with strong contrast.** All text token pairs exceed WCAG AA 4.5:1 in both themes, most exceed 7:1
   (§9.2). No view uses hard-coded colours except one in `GuestShowsPrintView` (paper).
5. **Placement Day is fast and legible.** Status in words per location, Copy Picture as the single primary action,
   restriction feedback that is specific ("Admissions One needs Supervisor & Above: Synthetic Kim (Team Lead). Not
   saved."), and a picture that wraps long multi-name entries correctly (`P40D-DayNotAllowed`, `P40C-DayPreview`).
6. **Accessible naming discipline.** Navigation items, glyph-only buttons (⋯, Actions), filters, price edit buttons
   ("Edit display price for X, currently $Y"), status lines (`LiveSetting="Polite"`) all carry names.

---

## 6. Professional scorecard

Scale: **5** exemplary, no meaningful issues · **4** good, minor issues · **3** adequate, noticeable friction a trained
user works around · **2** poor, frequent friction or errors · **1** unfit. Expert judgement from the evidence in this
record; not a certification.

| Dimension | Score | Basis |
|---|---|---|
| Visual consistency | **4** | Shared tokens, consistent cards, hairlines and type in most screens. Deductions: four date-navigation designs, three header patterns, stock date picker in Location rules, `Actions ▾` text caret vs icon chevron, ~150 hard-coded font sizes (UX-08, UX-09, UX-13). |
| Navigation and discoverability | **3** | Seven clear sidebar sections with labels. But Print Shows, Morning Message and the roster each have one hidden entry point; PDF inclusion is split across three tabs (UX-01, UX-10, UX-17). |
| Task efficiency | **3** | Day-to-day editing and Placement Day are efficient. Guest show printing for today takes ≥ 5 interactions from launch; checking what will print requires visiting three tabs; Week needs horizontal scrolling at 1280 px (UX-01, UX-04, UX-10). |
| Information clarity | **4** | Excellent provenance and freshness wording. Deductions: raw math on the Dashboard, "Assigned" for half-staffed locations, dense Season Pass source sentence, overlapping PDF action names (UX-02, UX-06, UX-07, UX-12). |
| Accessibility readiness | **3** | Strong source-level semantics and contrast; reduced-motion supported. Unverified on Windows/Narrator; colour-only Week conflict fill; 11–11.5 px secondary text; error style missing outside Passdown (UX-03, UX-05, UX-13). Score reflects readiness, not compliance. |
| Responsiveness | **4** | Mac measurements show sub-30 ms Placement steps and 13 ms first preview work after warm-up. Not Windows evidence; Day↔Week switch still rebuilds (75–150 ms on Mac). |
| Operational suitability | **4** | Built around the real admissions day; safe defaults; never invents data. Deductions where a mistake is easy and invisible (unprinted Shows section, missing Close shift). |
| Overall product cohesion | **3** | Core Phase 35 screens feel like one product; later features (Placement, Morning Message, Print Shows, roster) are individually good but attach to different places with slightly different chrome. |

---

## 7. Screen-by-screen assessment

### 7.1 Dashboard (`Dashboard35E-*`, `Dashboard37C-*`)
- **Works:** hours band with gate times and Early Ride Time; pricing card with "Verified 6:05 AM ET"; weather card with
  an icon + text alert banner (`Dashboard37C-Alerts`), observed vs forecast clearly separated; stale state named in words
  (`Dashboard35E-Stale`).
- **Issues:** Daily Feature shows raw TeX (UX-02). Quick actions are only Open Passdown / Review Notes; nothing links to
  today's Placement or to printing shows for a guest (UX-10). The Shows card header's "latest check failed" is small grey
  text in a two-line right-aligned caption, easy to miss (`Dashboard35E-Stale`).

### 7.2 Calendar (`Calendar37D-*`, `Calendar-*`)
- **Works:** month grid with hours, Finalized / Draft labels and note counts; selected-date panel with park
  information, weather with an hourly disclosure, Pass Perks, Passdown status and actions.
- **Issues:** two date navigations on one page ("‹ Previous / Today / Next ›" for months and "‹ ›" for the selected
  date); cell text truncates ("NOT PUBLISH…", "1 Note · 1 Imp…", `Calendar37D-Today`) — full text is in the side panel, so
  low severity (UX-14). Page title "Operations Calendar" vs sidebar "Calendar" (acceptable).

### 7.3 Associate Passdown (`Associate-*`, `Workspace-*`, `P35C-*`, `P35D-*`)
- **Works:** toolbar with compact date control, draft chip, Create PDF and Actions; section tabs with a notes count;
  "Official" / "Entered here" / "Your setting" source tags; math preview under the Daily Feature editor.
- **Issues:** the Include in Passdown panel gives no count or eligibility for any section (UX-01). Overview's official
  events box repeats itself ("Event schedule not available yet — it is checked with the other official data." followed by
  "Event schedule not checked yet.") (UX-11). The live preview defaults to ~45 % at 1280 px, which shows layout but not
  readable text (UX-15; approved behaviour, optional).

### 7.4 Products & Pricing and Season Passes — see §14.

### 7.5 Shows and Print Shows — see §13.

### 7.6 Printing and documents
- Classic, Compact and Modern previews render the same content with distinct density (`Preview-Compact`, `Preview-Modern`).
- Action naming overlaps (UX-07): **Create PDF** (toolbar primary; builds from the saved draft with preflight checks and a
  save dialog), **Save PDF** (preview toolbar and Actions menu; saves the previewed bytes) and **Print** (preview toolbar,
  Actions menu, Ctrl+P). The three are individually correct; together they invite "which one do I press?".
- Finalization is automatic (Phase 9) and History holds frozen PDFs; there is no visible "finalize" action, which is
  consistent with the approved design.

### 7.7 Admissions Placement — see §12.

### 7.8 Administration (Settings, History, Updates)
- Settings is one long page with a nine-item section list (Appearance, Passdown Defaults, Admissions Roster, Calendar,
  Data Refresh, Personal Sync, Diagnostics, Application Updates, About). The list scrolls the page to the group; the
  update badge on the Settings sidebar item signals availability.
- The **Admissions Roster** is operational data living among device preferences (UX-17).
- Application Updates states its rule in one line ("Signed releases only. Nothing is downloaded or installed until you
  choose to.") with installed version and status; About shows version + commit, running folder (with a warning when it
  is an older copy) and What's New (`P35F-Settings-About`). Clear and trustworthy.
- History (`P35F-History`) is a strong list-detail: "Finalized — Read Only", origin (Scheduled / Recovery / Manual) and
  "PDF available / No PDF" chips, a read-only explanation, Open Final PDF and Save PDF Copy. No issues found.

### 7.9 Morning Message (`P40-MorningMessage`)
- Clear split between inputs (greeting, weather / heading / picture switches, break plan, reminders, OD notes) and a
  live preview; explains what comes from the Passdown and what each copy button includes ("The placement picture goes in
  Copy Formatted only"). Three copy actions (Copy Picture, Copy Plain Text, Copy Formatted) with Copy Formatted primary.
- Issues: reachable only from Passdown → Actions (UX-10); its error line uses the unstyled `copyError` class (UX-03).

### 7.10 Narrow window (960×640)
- The sidebar collapses to icons and the Passdown preview hides behind **Show Preview**; Include in Passdown keeps its
  two columns; Placement Day keeps all columns (Breaker / Float moves below the fold) (`narrow-*`). Week loses most of
  the week to horizontal scrolling (UX-04). Collapsed icons rely on tooltips for meaning (checked in source:
  `ToolTip.ServiceEnabled` follows the collapsed state). Calendar, Placement (table) and History (archive box) are
  distinct; Passdown and Operational Notes are both document shapes and are the easiest pair to confuse — verify with a
  new user on Windows (§19 item 6).

---

## 8. End-to-end workflows

Interaction counts are **counted from the UI structure** (clicks/keypresses to reach the outcome on a warm app), not
timed. "Launch" means the app opened on its default section (Dashboard).

| # | Journey | Start → path | Interactions | Observed outcome / friction | Opportunity |
|---|---|---|---|---|---|
| 1 | Today's operating status | Launch → Dashboard | 0 | Hours, gates, ERT, prices, weather, shows, notes, Pass Perks above or just below the fold. Stale states named. | Keep. |
| 2 | Hours/weather for another date | Sidebar Calendar → date cell (→ Hourly forecast) | 2 (3) | Clear; selected-date panel scrolls for long content. Two date navigators on the page. | Unify navigator style (UX-08). |
| 3 | Verify admission prices are current | Dashboard pricing card (0) or View Pricing → Products | 0–1 (+scroll) | "Verified 6:05 AM ET" / "Stale — showing the last verified price" per row. Season Passes need scrolling past Daily Admission and Fast Lane. | Season Pass status line (UX-12). |
| 4 | Update draft and confirm saved | Sidebar Passdown → edit field | 1 + typing | Chip shows "Saved on this computer at …"; failure is red with Retry Save. | Keep. |
| 5 | Find shows for a guest (today) | Dashboard Shows card | 0 | Visible; "+12 more" expands. Another date: Passdown → date picker → Shows tab (≈ 4). | Calendar panel already lists shows status; see UX-10. |
| 6 | Print the guest Shows handout | Sidebar Passdown → Shows tab → Print Shows → Print… → Windows Print | 5 | Works; dialog is excellent. Entry point only on the Passdown Shows tab; another date also requires changing the Passdown date (2–3 more). | Add Print Shows entry on Dashboard Shows card / Calendar panel (UX-10). |
| 7 | Choose what the full PDF includes | Overview Include checkboxes → Products rows → Shows rows | 3 tabs, n ticks | No single summary; Shows can be "on" with 0 selected; Season Passes off by default for new dates (Phase 31D) — preview is the only feedback. | Inclusion summaries (UX-01). |
| 8 | Generate and print the Passdown | Preview Print (or Ctrl+P, or Actions → Print…) | 1–2 + dialog | Works. Create PDF vs Save PDF naming overlaps (UX-07). | Clarify labels (UX-07). |
| 9 | Create Placement for a busy day | Sidebar Placement (Day default) → Actions → Copy from previous date → edit cells | 3 + edits | Fast; suggestions and roster rules work. Half-staffed location still reads "Assigned" (UX-06). | UX-06. |
| 10 | Assign from roster, see unassigned | Roster toggle → Unassigned filter | 2 | Panel shows "9 of 10 roster members placed" and each person's spot. Suggestion list does not mark people already placed (UX-18). Panel narrows the name fields (`P40D-RosterPanel`). | UX-18. |
| 11 | Day ↔ Week | Segment Day / Week | 1 | Works; Week at 1280 px shows Mon–Thu + part of Fri, names truncated (UX-04). | UX-04. |
| 12 | Copy Placement picture for Teams | Copy Picture | 1 + paste | Status "Placement picture copied. Paste it into Teams." Error state not styled as error (UX-03). Clipboard on Windows not verified here. | UX-03. |
| 13 | Prepare Morning Message | Sidebar Passdown → Actions → Morning Message… → Copy Formatted | 4 | Includes the placement picture (and its own Copy Picture). Not reachable from Placement, where the picture is made. | Consider an entry in Placement Actions (UX-10). |
| 14 | Find a previous finalized Passdown | Sidebar History → select date | 2 (+search) | List-detail with frozen PDF. Also Calendar → date → View Finalized History. | Keep. |
| 15 | Change a local setting | Sidebar Settings → section list → control | 2–3 | Clear grouping and section jump list; effect text is inline. | Keep. |
| 16 | Review updates / version | Sidebar Settings (badge when available) → Application Updates / About | 2 | Installed version, status, last checked, release notes title. | Keep. |

Outside Placement the geometry reports show no horizontal overflow (§4). Vertical scrolling is expected on Overview,
Products and Settings; the notable scrolling is horizontal in Week view (542 px at 1280×860) and vertical in the
Calendar selected-date panel on shorter windows.

---

## 9. Accessibility assessment

### 9.1 Confirmed (source or render evidence)
- **A-1 (UX-03).** `TextBlock.copyError` is defined only in `AssociateView.axaml`; `PlacementView.axaml` (status line,
  Copy Picture failures) and `MorningMessageView.axaml` apply the class, so their error messages render in the default
  foreground, indistinguishable from success messages except by wording. (Already noted for the Morning Message in Phase 41A §11, "Known
  limitations".)
- **A-2 (UX-05).** Week view marks "names on a location closed that date" with an amber cell fill
  (`Border.weekDateCell.conflict`, `PlacementView.axaml:167`); the explanation is only in the tooltip and the context
  menu. Sighted keyboard users and colour-blind users get no visible text cue (`P40-Week`, Mon–Thu rows).
- **A-3 (UX-13).** Secondary text at 11 px and 11.5 px is common (Dashboard weather notes, Pass Perks notes, Placement
  hours/hidden-location labels; token `PassdownFontSizeTableHeader` = 11, `Caption` = 11.5). Readable at 100 % on a
  good monitor; marginal on a 1366×768 laptop or VM at 100 %.
- **Positive:** dialogs (Print Shows, Morning Message) move focus in and restore it on close; navigation, glyph buttons,
  filters and price editors have names; status lines use `LiveSetting="Polite"`; Interface animations respect Windows
  reduced motion (`Settings-AnimationsWindowsReduced`); keyboard shortcuts exist for Print (Ctrl+P) and preview zoom/page.

### 9.2 Contrast (WCAG 2.x formula, actual token colours)

| Pair | Light | Dark |
|---|---|---|
| Primary text / surface | 16.56:1 | 13.24:1 |
| Secondary text / surface | 7.92:1 | 8.71:1 |
| Muted text / surface | 5.65:1 (5.14:1 on app background) | 6.48:1 (5.93:1 on secondary surface) |
| Accent text / surface | 6.81:1 | 7.80:1 |
| White on accent (primary buttons) | 6.81:1 | 5.25:1 |
| Success / warning / error / stale on their tinted backgrounds | 5.65 / 5.28 / 5.58 / 5.60:1 | success 6.64:1; warning on surface 8.32:1 |
| Selected foreground / selected background | 7.54:1 | 7.87:1 |
| Disabled text / surface | 3.11:1 | 3.43:1 (exempt for disabled controls) |
| Input/strong border / surface (non-text, 3:1) | 3.31:1 | 3.73:1 |
| Card border / surface | 1.40:1 | 1.39:1 (decorative; cards also separated by background and spacing) |
| Focus border / surface | 16.56:1 | 13.24:1 |

All text pairs pass AA; most pass AAA. Rendering on Windows (ClearType, font hinting) can still change perceived
legibility of 11 px text.

### 9.3 Probable risks (need Windows verification)
- Week grid and Placement Day name fields at 125–200 % scaling (more truncation, more horizontal scrolling).
- Tab order through the Week grid (each cell is text until focused, R8) — long Tab sequences; no skip-to-next-date.
- Narrator reading of prices ("$64.99", "From $40.00", "Renewal offer $89.00") and of the Placement status column.
- Calendar month grid keyboard navigation and what Narrator announces for a cell ("17, 6 PM–12 AM, Draft in progress,
  1 Note · 1 Important").
- The 45 % live preview and the Placement picture preview are images; screen-reader users rely on the editor content
  (acceptable, but untested).

### 9.4 Items requiring Narrator / manual Windows verification
See §19. No accessibility compliance is claimed.

---

## 10. Visual consistency findings

| Element | Observed variants | Evidence |
|---|---|---|
| Page header | Date-over-title (Dashboard); title + subtitle (Calendar, Placement); title + inline toolbar (Passdown) | `Dashboard35E-Typical`, `Calendar37D-Today`, `P40C-Day`, `Associate-Overview` |
| Date navigation | Bordered compact picker `‹ 📅 Oct 17, 2026 ⌄ ›` (Passdown); `‹ Saturday, October 17, 2026 › Today` (Placement); `‹ Previous · Today · Next ›` buttons + `‹ ›` (Calendar); stock `CalendarDatePicker` with "11" glyph (Location rules) | same, plus `P40-Locations` |
| Menu button | `Actions` + vector chevron (Passdown) vs `Actions ▾` text caret (Placement) | `Popup-Actions`, `P40C-Day` |
| Segmented controls | Filled accent pill for active (Placement filters, Day/Week/Overview, Roster); underline for section tabs (Passdown) — two patterns, both reasonable | `P40C-Day`, `Associate-Overview` |
| Type sizes | Tokens 11/11.5/12/12.5/14/20/22; views add 13, 15, 16, 17, 18 and repeat token values as literals (~150 `FontSize=` in views) | `grep FontSize Views/*.axaml` |

None of these is individually harmful; together they are what makes later features feel "attached". A small,
token-level consistency pass would address most of them without redesign (§18).

---

## 11. Performance findings (existing measurements only)

All numbers are from repository records on the development Mac; **none are Windows measurements**.

| Operation | Measured (Mac) | Source |
|---|---|---|
| First preview PDF work after warm-up | 82.3 → 13.3 ms median | Phase 34B2 §5 |
| Price History product switch (20,000 observations) | 65.9 → 0.46 ms | Phase 34B2 |
| Associate date load / Calendar month load | 0.25–0.78 ms | Phase 34B2 §7; 40D §3 |
| Placement Week next / previous | 464 → 25 ms (seven-day), 6 ms (Mon–Tue closed) | Phase 40D §11 |
| Placement Day next / previous | 68 → 10 ms | Phase 40D §11 |
| Returning to Placement (Week shown) | 454 → 4–8 ms | Phase 40D §11 |
| Day → Week switch | 141–150 ms (unchanged by F) | Phase 40D §11 |
| Week → Day switch | 75–119 ms | Phase 40D §11 |
| Typing a name in a Week cell (+ save) | 1.6 ms | Phase 40D §11 |
| Soak, 1,200 placement operations | heap 102 → 93 MB; visuals stable | Phase 40D §11 |

**Assessment.** On the Mac, every routine interaction is below the 100 ms threshold where users perceive delay, except
the Day↔Week switch (75–150 ms), which is noticeable only as a brief redraw. The owner's original slowness report came
from a Windows VM with software rendering (40D §3), where costs can be several times higher. **Recommendation: measure
Day↔Week and Week step on the owner's Windows machine before any further optimization**; do not optimize speculatively.
Printing at 600 DPI allocates ~225 MB transiently per page (34B2 §8, proposal §9.3) — worth watching on low-memory
Windows PCs, not a UI issue.

---

## 12. Admissions Placement assessment

- **Assignment speed:** good. Text-until-focused cells, roster suggestions after two letters, multi-name "A/B"
  completion, Copy from previous date, and Copy week to next week reduce typing.
- **Day/Week navigation:** one click; date steppers have Today / This week. Mac timings are excellent (§11).
- **Roster suggestions (UX-18):** the list shows names only; it does not indicate who is already placed on that shift
  (`P40D-DaySuggestions` offers Synthetic Brooks, already at Toll Plaza Open). The roster panel knows this.
- **Name restrictions:** Admissions One refusal is clear (red outline + reason + "Not saved."). Minor: that row's Status
  still reads "Assigned" while the entry is refused (`P40D-DayNotAllowed`).
- **Assigned / unassigned visibility (UX-06):** a location with only one shift filled shows "Assigned", is counted in
  "7 assigned", and is excluded from the Unassigned filter (`PlacementRowViewModels.cs:126`, `P40C-Day` Toll Plaza). Spec
  §24A deliberately makes empty fields neutral, so this is an **owner decision**, not a defect — but it is the one place
  where a real staffing gap is easy to miss.
- **Week grid density (UX-04):** at 1280 px, ~4.3 of 7 days fit; Fri–Sun need horizontal scroll; Close names truncate to
  ~10 characters ("Synthetic L…"). The fixture's "Synthetic " prefix exaggerates this; with real first-name + initial
  entries truncation would be less, but weekend visibility remains. Frozen location column and headers work.
- **Closed and hidden locations:** "Closed" in italics per date; closed-day toggle; hidden locations labelled. Conflict
  cells colour-only (UX-05).
- **Breaker / Float:** clear four-slot row in Day; rows in Week; shown in the picture.
- **Placement picture:** readable, wraps multi-name entries, colour stripes match the editor (`P40C-DayPreview`). The
  in-app preview is a thumbnail; that is acceptable because Copy Picture copies the full-resolution image.
- **Copy Picture feedback:** success message in words; failures not styled as errors (UX-03).
- **Long names:** wrapped in the picture and Overview; clipped in Day text boxes when unfocused, more so with the
  roster panel open (UX-18 note).
- **Busy vs quiet days:** the Day table is identical in both; Overview Upcoming gives a factual month summary
  ("Placement saved · 7 assigned · 4 closed", "Not started", "Park closed").

The accepted Phase 40 design should be preserved. UX-04, UX-05 and UX-06 are refinements, not redesigns.

---

## 13. Print Shows assessment

- **Discoverability (UX-10):** the button sits beside Select all / Clear on Passdown → Shows. A supervisor asked by a
  guest is usually on the Dashboard or Calendar, which both show the schedule but offer no print. Five interactions from
  launch for today; more for another date because the Passdown date must change.
- **Selected-date clarity:** excellent — date in the dialog title area and on the printout.
- **Preview readability:** the page renders large enough to read at 1280×860; two-page schedules scroll and report
  "2 pages · US Letter" (`P41A-PrintShows-Busy`). Two readable pages are better than one cramped page; the current
  pagination rule is sound.
- **Labels:** "Print…" (primary) and "Save PDF…" are clear and consistent with Windows conventions.
- **Empty / unverified states:** reason in words, buttons disabled (`P41A-PrintShows-Closed`).
- **Freshness:** stale caution in an amber band, not printed (`P41A-PrintShows-Stale`).
- **Guest-facing hierarchy:** title, full date, show / venue, times in a grid, small source note. Appropriate.
- **Observed background state:** in `P41A-PrintShows-Closed` the Shows page behind the dialog reads "2 of 2 shows
  selected" and "Selected shows print on the Passdown." although the park is closed and the visible row says "won't
  print" — the inclusion-clarity issue (UX-01) in miniature.

---

## 14. Season Pass pricing assessment

Evidence: `P35C-Products-PreviewHidden`, `Associate-Memberships`, `Associate-Products-Scroll1400`; source
`ProductRowViewModel.cs`.

| Question | Distinguishable? | Notes |
|---|---|---|
| Gold / Silver / Prestige | Yes | Separate rows with official name, year, reference price and "Buy by" date. |
| Memberships vs passes | Partly | Separate rows in the group, but Membership rows carry no "not printed" note (`NotPrintedNoteText` is null for memberships), while unavailable pass options do. |
| New-purchase vs renewal | Yes | Renewal is a note on the pass row ("Renewal offer $89.00"); only new-purchase prices print. Whether renewal prints is not stated on the row. |
| Promotional offers | Yes | Current Deals / Upcoming / Expired sections, "Reference information below is not automatically included…" |
| Manual overrides | Yes | "Manual override" under the display price; official price stays visible. |
| Previously verified | Yes | "Stale — showing the last verified price." per row. |
| Current official availability | Partly | Group source line packs URL, verification time and counts into one sentence ("Verified 3 Season Passes, 2 renewal offers, 2 Memberships (1 not available). Official note: …"). |
| Why a product is absent from the PDF | **No single answer** | Depends on the Season Passes section switch (off by default for new dates unless Settings → Passdown Defaults), the row checkbox, availability, archived state and the new-purchase rule. The Phase 41A §12 table is accurate but lives only in a developer record. |

Recommendation: a short per-row "Prints" / "Not printed — reason" line (reusing existing reasons) and a group header
that says "Season Passes section is off — none print" when the switch is off (UX-01, UX-12). No new data needed.

---

## 15. Prioritized findings

Effort: XS < ½ day · S ≤ 1 day · M 2–4 days · L > 1 week. "Defect" = behaviour contrary to the spec or an evident bug;
otherwise "Design".

| ID | Screen / workflow | Sev. | Type | Evidence | Observed issue | Why it matters / who | Proposed improvement (minimal) | Effort | Regression risk | Windows verify |
|---|---|---|---|---|---|---|---|---|---|---|
| UX-01 | Passdown inclusion (Overview, Products, Shows) | **P1** | Design | `Associate-PassdownChoices`, `Associate-ShowsPage`, `-Off`, `P41A-PrintShows-Closed`, `Settings-AnimationsWindowsReduced` (Passdown Defaults: Season Passes and Shows unchecked); `AssociateViewModel.cs:727-750`; owner report 41A §12 | Section switches show no count or eligibility; Shows page says "Selected shows print on the Passdown." with 0 selected or none eligible; Season Passes default off for new dates. | Supervisors believe a section will print and discover otherwise on paper (already happened on Windows). All Passdown authors. | Summary text beside each Overview checkbox ("Shows · 2 of 5 selected", "Shows · on, none selected — won't print", "Season Passes · 3 will print"); make the Shows inclusion line reflect 0 selected; optional inline "Include Shows" switch on the Shows page bound to the same property. Presentation only. | S | Low (text and one bound checkbox; no data change) | Yes |
| UX-02 | Dashboard → Today's Passdown | P2 | Defect | `Dashboard35E-Typical`, `-Stale`; `DashboardView.axaml:416` | Daily Feature shows raw math markup. | Looks broken on the first screen everyone sees. | Render with the existing `DailyFeatureMathPreview` control or a plain-text form of `DailyFeatureMathText.Analyze`. | S | Low | No (visual check optional) |
| UX-03 | Placement status, Morning Message | P2 | Defect | `AssociateView.axaml` (only definition of `TextBlock.copyError`); usages in `PlacementView.axaml`, `MorningMessageView.axaml` | Error messages not styled as errors outside Passdown. | Copy failures look like normal notes. Placement users. | Move the `copyError` style to `PassdownStyles.axaml` (shared). | XS | Very low | Yes (confirm red error) |
| UX-04 | Placement Week | P2 | Design | `P40-Week` (1280 and 960); geometry 542 / 710 px overflow | ~4.3 days visible at 1280 px; weekend off-screen; names truncated. | Weekend planning needs horizontal scroll; full names only on focus/tooltip. Placement planners. | Option A: when opening Week, scroll to Today / first operating day. Option B: reduce `WeekMinShiftWidth` slightly or allow wrap to two lines in cells. Owner chooses; measure on Windows first. | S–M | Medium (accepted layout) | Yes |
| UX-05 | Placement Week conflicts | P2 | A11y | `P40-Week`; `PlacementView.axaml:167, 539` | Amber fill conveys "names on a closed location" without visible text. | Colour-only status (WCAG 1.4.1 risk). | Add a small "Closed" / warning glyph text in the cell and a one-line legend like the duplicate warning. | S | Low | Yes |
| UX-06 | Placement Day status / filters | P2 | Design (owner decision) | `P40C-Day` Toll Plaza; `PlacementRowViewModels.cs:126`; spec §24A Day view | A location with one empty shift reads "Assigned", counts as assigned, hidden from Unassigned filter. | A missing Close is easy to miss on a busy day. | Status "Open assigned · Close empty" and include such rows in Unassigned; summary "7 assigned (1 partly)". Requires spec §24A wording approval. | S | Low–medium | Yes |
| UX-07 | PDF actions | P2 | Design | `Popup-Actions`, `Associate-Overview`; `AssociateViewModel.CreatePdfAsync` | Create PDF, Save PDF (×2) and Print (×3 incl. Ctrl+P) overlap in meaning. | New users hesitate; risk of thinking Create PDF finalizes. | Label/tooltips only: e.g. primary "Save PDF…" with tooltip naming the style, or keep "Create PDF" and rename preview "Save PDF" to "Save this preview…". Owner decision. | XS–S | Low (labels) | Yes |
| UX-08 | Date navigation (all) | P2 | Consistency | §10 table | Four date-control designs. | Small re-learning per screen; looks assembled. | Align stepper visuals (one shared style for ‹ › and Today) without changing behaviour; replace stock picker glyph in Location rules. | M | Medium | Yes |
| UX-10 | Print Shows / Morning Message discoverability | P2 | Design | `Dashboard35E-Typical`, `Calendar37D-Today`, `P41A-ShowsPage`, `Popup-Actions` | Print Shows only in Passdown → Shows; Morning Message only in Passdown → Actions. | Guest waiting; picture made in Placement but message composed elsewhere. | "Print Shows" link on the Dashboard Shows card (today) opening the same dialog; "Morning Message…" in Placement Actions. Spec §12.1 ties Print Shows to the Passdown date — needs owner approval. | S–M | Low–medium | Yes |
| UX-12 | Season Passes group | P2 | Design | `P35C-Products-PreviewHidden`; `ProductRowViewModel.cs:82` | Dense source sentence; Membership rows lack "not printed"; renewal print rule not stated. | Supervisors must interpret source wording to predict the PDF. | Split source line into "Verified Oct 17, 6:05 AM" + disclosure; show "Reference only — not printed" on memberships and "Renewal (not printed)" on renewal notes. | S | Low | No |
| UX-09 | Page headers / Actions menu | P3 | Consistency | §10 | Three header patterns; `Actions ▾` text caret. | Cohesion. | Use the Passdown chevron icon in Placement; consistent title/subtitle pattern. | S | Low | No |
| UX-11 | Overview events box; Shows page note | P3 | Copy | `Associate-Overview`, `Associate-ShowsPage` | Repeated messages ("not available yet…" + "not checked yet"; inclusion line + footer note). | Noise. | Keep one sentence each. | XS | Very low | No |
| UX-13 | Type scale | P3 | Consistency / A11y | `grep FontSize`; tokens | ~150 literal sizes; 11–11.5 px secondary text. | Legibility at 100 % on small screens; drift. | Replace literals with tokens over time; consider raising Caption/TableHeader by 0.5–1 px after Windows check. | M | Medium (visual churn) | Yes |
| UX-14 | Calendar cells | P3 | Design | `Calendar37D-Today` | "NOT PUBLISH…", "1 Note · 1 Imp…" truncated. | Minor; panel shows full text. | Shorter labels ("Not published", "1 Note · !") or tooltip. | XS | Very low | Yes |
| UX-15 | Live preview default zoom | P3 | Design (approved) | `Associate-PassdownChoices` | ~45 % default is unreadable. | Users zoom anyway. | None required; optionally remember last zoom per session. | — | — | No |
| UX-16 | Keyboard shortcuts | P3 | A11y / efficiency | `*.axaml` KeyBindings | Only Ctrl+P and preview keys; no section or date-step shortcuts. | Keyboard-heavy users. | Ctrl+1…7 for sections, Alt+←/→ for date steps (no new behaviour). | S | Low | Yes |
| UX-17 | Settings → Admissions Roster | P3 | IA | `P40D-Roster` | Operational roster lives among device settings. | Findability. | Keep; label in Placement ("Roster · Edit…") already exists. Revisit only if users report it. | — | — | No |
| UX-18 | Placement suggestions / Day fields | P3 | Design | `P40D-DaySuggestions`, `P40D-RosterPanel`, `P40C-Day` | Suggestions don't show who is already placed; unfocused long entries clip; Admissions One status "Assigned" while refused. | Small avoidable double-placements (duplicates are flagged afterwards). | Grey "· Toll Plaza Open" hint in suggestion items; tooltip with full entry; status "Not saved" for refused rows. | S | Low | Yes |

No P0. One P1 (UX-01), which is a clarity gap — not a correctness, safety or data-loss defect and not an RC.16
regression.

---

## 16. Top five recommendations for RC.16 consideration

Ranked by operational benefit × frequency ÷ (effort × risk).

1. **UX-01 Inclusion summaries** (quick win, S, low risk). Highest benefit: prevents the "it didn't print" surprise the
   owner already experienced. Text beside Overview checkboxes + accurate Shows inclusion line; no data change.
2. **UX-03 Shared error style** (quick win, XS, very low risk). One style moved; fixes a real defect in two screens.
3. **UX-02 Dashboard Daily Feature rendering** (quick win, S, low risk). First-screen credibility.
4. **UX-06 Partly staffed locations** (S, low–medium risk, needs owner wording decision). Prevents a missed shift on busy
   days.
5. **UX-10 Print Shows from the Dashboard Shows card** (S–M, needs owner approval because §12.1 binds the dialog to
   the Passdown date). Saves ~3 interactions while a guest waits.

Substantial future work (not for RC.16): UX-04 Week density (measure on Windows first), UX-08 unified date controls,
UX-13 type-scale cleanup, UX-05 Week conflict cues (small but touches the accepted grid).

---

## 17. Quick wins (≤ 1 day each, presentation only)

UX-01, UX-02, UX-03, UX-07 (labels only), UX-09 (caret icon), UX-11 (copy), UX-12 (row notes), UX-14 (labels).

## 18. Deferred improvements

UX-04, UX-05, UX-06 (after owner decision), UX-08, UX-10 (after owner decision), UX-13, UX-16, UX-17, UX-18; a
consistency pass across page headers and date controls; Windows measurement of Day↔Week before any optimization.

---

## 19. Windows verification needs (owner checklist)

Use the latest local-test package already built for 41B (`RC16-Phase41B2-LOCALTEST`) — no new package was built.
About 30 minutes. Record pass / note per item.

1. **Scaling:** at 100 %, 125 % and 150 % (Settings → Display), open Dashboard, Passdown Overview, Placement Day and
   Week. Note any clipped text, overlapped controls or new horizontal scrolling. At 150 %, how many Week days are visible
   without scrolling?
2. **Light / Dark:** switch theme in Settings → Appearance; check Week conflict (amber) cells and the Placement status
   line remain readable.
3. **Keyboard only:** from launch, Tab to Passdown, edit Projected Attendance, open Actions with Enter, print with
   Ctrl+P, close with Escape. Is the focus outline always visible? Tab through one Week row — is the order left-to-right
   by date?
4. **Narrator (Win+Ctrl+Enter):** on Products & Pricing, move to a Season Pass row and its Edit button — does Narrator
   read the name and price sensibly? On Placement Day, does it read the Status column? On Print Shows, is the dialog
   announced when it opens?
5. **Long text / density:** enter a long two-person entry ("Firstname Lastname/Firstname Lastname") in Day and Week; is
   the full text available on hover?
6. **Sidebar discoverability:** collapse the sidebar; hover each icon — are tooltips shown, and are icons
   distinguishable without labels?
7. **Placement Week scrolling:** at your normal window size, can you see Saturday and Sunday without scrolling?
8. **Print Shows:** print one schedule to the real printer and Save PDF once; check the dialog is fully visible at 125 %.
9. **Passdown printing:** print a Classic Passdown; confirm Shows and Season Passes appear when switched on and selected.
10. **Responsiveness:** subjectively rate Day↔Week switch and next-week stepping (instant / short pause / slow). If
    "slow", note the PC model.
11. **Errors:** (optional) try Copy Picture while another app holds the clipboard; is the error message visually distinct?

---

## 20. RC.16 release-readiness implications

- No P0 found. No finding blocks RC.16 by itself.
- **UX-01 (P1)** is a known, long-standing clarity gap rather than an RC.16 regression. Options: (a) ship RC.16 unchanged
  and list it as a known limitation in release notes; (b) approve the small presentation-only fix first (≈ 1 day plus
  tests). The auditor recommends (b) because the owner already lost time to it on Windows, but (a) is defensible.
- UX-02 and UX-03 are low-risk quick wins worth bundling if any UI change is approved for RC.16.
- RC.16 readiness still depends on existing items outside this audit: owner Windows acceptance recorded for 41A Print
  Shows; 40D/40E/41B records updated with the acceptance the brief reports; 41B committed; the Phase 39 Morning
  Message and Phase 40 Placement acceptance status per spec §4.4.

---

## 21. Product specification review status

**Product specification:** Reviewed — no changes required. This audit recommends changes but none is approved; `AGENT_BUILD_SPEC.md` was not
edited. Recommendations that would change approved wording need owner approval first: UX-06 (§24A Day view "Assigned"),
UX-10 (§12.1 Print Shows bound to the Passdown date). Observed: §4.4 still lists Morning Message, Admissions Placement
and Print Shows as "not active until validated on Windows, accepted and released" — accurate until RC.16 ships.

## 22. Architecture documentation review status

**Architecture documentation:** Reviewed — no changes required. No source, dependency, DI, state, persistence, sync, PDF, threading, configuration or
packaging change was made. Documentation-only addition (this record). Screenshots are stored in the ignored
`artifacts/review/phase42-ui-audit/` folder.
