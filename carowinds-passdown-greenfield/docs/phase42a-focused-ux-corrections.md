# Phase 42A — Focused UX clarity, rendering and accessibility corrections

**Windows acceptance (added 2026-12-11, RC.16 close-out):** owner reported "everything works" on `RC16-Phase42A1-LOCALTEST` — see §21.

Status: implemented locally and validated on Mac (automated tests and headless captures). **Windows acceptance:
NOT EXECUTED** — awaiting the owner. Not pushed, merged, tagged, signed or published.

| | |
|---|---|
| Branch | `feature/admissions-placement` |
| Starting commit | `8a8ecc2` (Phase 41A follow-up record) |
| Ending commits | See §19 (Phase 42A commits only; this record is committed last) |
| Reviewed source baseline | `8a8ecc2` plus the Phase 42A commits listed in §19 plus the uncommitted Phase 41B working tree (see next row) |
| Dirty-tree caveats | The Phase 41B Season Pass changes (retrieval sources, fixtures, tests, two spec/architecture lines, `docs/phase41b-season-pass-named-options.md`) remain uncommitted and untouched; the Phase 38A audit report stays staged and uncommitted; `docs/phase42-professional-ui-ux-audit.md` stays uncommitted. Tests, captures and the LOCALTEST package were built from this working tree, so they include Phase 41B. |
| Authorization | Owner brief "Phase 42A, Focused UX Clarity, Rendering and Accessibility Corrections" (2026-12-11): implement UX-01, UX-02, UX-03 and UX-05 of the Phase 42 audit only |
| Release status | RC.15 is the latest published release (prerelease, tag → `19cbf8b`); RC.16 not prepared. Source `<Version>` unchanged |
| Database schema / sync formats | Unchanged (no storage, draft, preference or Personal Sync change) |

## 1. Scope

Approved and implemented: **UX-01** Passdown printing clarity (Overview Include in Passdown summaries and the Shows
page line), **UX-02** Dashboard Daily Feature math rendering, **UX-03** shared copy/print error style, **UX-05** Week
conflict text. Deferred (not touched): UX-04, UX-06, UX-07, UX-08, UX-09, UX-10, UX-11, UX-12, UX-13, UX-14, UX-16,
UX-17, UX-18; no date-picker unification, navigation change or Placement Insights.

## 2. Baseline

HEAD `8a8ecc2`, working tree identical to the Phase 42 inventory (Phase 41B changes, staged Phase 38A report, no
stashes). Baseline run before any edit: 6,984 deterministic tests (Domain 504, Application 1,608, Infrastructure
1,558, Documents 715, Ui mixed 2,323, run-alone classes 35 + 165 + 2 + 7 + 4 + 63 = 276) — all passed except the
guard `PhaseRecordImpactReviewTests.NewPhaseRecords_RecordProductSpecificationAndArchitectureStatus`, which failed on
the uncommitted Phase 42 audit document (its two maintenance status lines did not use the bold label form the guard
requires). Fixed in that document (wording of the two lines only); guards then 31/31.

## 3. UX-01 — Passdown printing clarity

- `Desktop/Presentation/PassdownInclusionSummary` (new) builds the captions from
  `AssociatePassdownDocumentModelBuilder.Build` — the PDF's own document model — run on the editor's fields applied to
  the loaded workspace (`WithDraftApplied(workspace, BuildDraft())`, the input `CapturePreviewRequest` gives the
  preview, Print, Save PDF and Create PDF). Shows = `model.Shows.Count` (the switch, the selection and
  `AssociateShowRow.IsPrintable` already applied); Season Passes = rows of the categories whose section is
  `SeasonPasses` (switch, product include, `IsPassdownExportable` — new-purchase only — and
  `!IsUnavailablePassOption` already applied; Memberships never print). No eligibility rule is repeated; the wording
  only explains a zero from the same workspace.
- Captions (secondary `overviewCaption` text under each checkbox, wrapped, Narrator name and help text, polite live
  region): Shows — "N of M shows will print." / "Off — Shows won't print." / "On, but no shows are selected — Shows
  won't print. Choose them on the Shows page." / "On, but this date has no show schedule — Shows won't print." / "On,
  but the selected shows aren't on this date's schedule — Shows won't print."; Season Passes — "N Season Pass
  price(s) will print." / "Off — Season Pass prices won't print." / "On, but no Season Pass prices will print —
  include them in Products & Pricing."
- Shows page: the misleading fixed "Selected shows print on the Passdown." is gone. The line now says "N selected
  show(s) will print on the Passdown.", or why nothing will (off — the original sentence pointing to Overview; none
  selected; no schedule; selected shows not on the schedule). Its warning class follows "won't print".
- `AssociateViewModel.RefreshPassdownInclusion` runs from `ScheduleAutosave` (switches, show selection, Select all /
  Clear, product include, price edits), `OnWorkspaceChanged` (load, Check Online, restored draft) and
  `OnSelectedDateChanged` (empty, hidden captions until the new date's workspace is loaded — never the previous date's
  counts). Synchronous pure formatting; a test bounds it below 5 ms per refresh (average of 200) on a typical workspace.
- Unchanged: auto-selection, default switches, draft persistence, eligibility, retrieval, pricing, overrides, PDF
  content and layout, Print Shows, Personal Sync, database.

## 4. UX-02 — Dashboard Daily Feature math

- `Desktop/Controls/DailyFeatureSummaryText` (new) replaces the Dashboard's Daily Feature TextBlock. Text with a
  formula `DailyFeatureMathText.Analyze` can lay out is drawn by the existing `MathParagraphView` (shared
  `MathParagraphRenderer`, the PDFs' renderer), prose and formulas together; plain text, malformed math, or no renderer
  → the same wrapped text as before. No new parser.
- The math fonts load on the thread pool the first time a formula is shown (measured on this Mac: 15–19 ms load, ~25 ms
  first layout); until then the text is shown as typed and the control switches when ready. Nothing is added at startup.
- `MathParagraphView` gains an optional `MaxLines` (default 0 = every line, as the Associate preview uses it): extra
  lines are left out and an ellipsis follows the last glyph, matching the plain text's two lines with an ellipsis.
- `OperationsDashboardPresentation` moves its 140-character summary cut back before a formula it would split (plain
  text is cut exactly as before).
- Theme: inherits `PassdownTextSecondaryBrush` and 11.5 px, so Light/Dark follow automatically. Narrator: the
  formatted view's name is the text as typed. Stored data, editing, PDF, serialization and syntax unchanged.

## 5. UX-03 — Shared error style

`TextBlock.copyError` moved from `AssociateView.axaml` (local) to `Themes/PassdownStyles.axaml` (app-wide), same
single setter (`Foreground = PassdownErrorBrush`). It is the only selector with that class, so nothing else is
affected. Placement (status line and range error) and the Morning Message status line now show failures in the error
colour (Light `#B3261E`, Dark `#F1958D`); Passdown is unchanged. Clipboard and error semantics unchanged.

## 6. UX-05 — Week conflict text

- A Week cell with names on a location its rule, exception or the park closure closes shows "Closed · assigned"
  (`PlacementRowViewModel.ConflictLabel`; 11 px semibold `PassdownWarningBrush`) under the names. Amber background
  kept as a second cue. Clean closures (no names) show no label.
- Narrator: `ConflictAutomationName` = "<Location>, <date>: closed but has names assigned. <status>" (e.g. "Has
  names, but closed — park closed"); tooltip = the status. Name fields keep their own names; focus order unchanged.
- `PlacementWeekRowViewModel.Measure` adds one line (16 px) to a row while any of its cells shows the label, so the
  label never covers a name; recomputed on the cell's `IsConflict` change (no per-cell layout work). Column widths
  and scrolling unchanged. Day view, Overview, the picture, Copy Picture and the Morning Message unchanged.
- Contrast: label on the conflict background 5.28:1 (Light), 6.74:1 (Dark).

## 7. Files changed

Source: `Controls/DailyFeatureSummaryText.cs` (new), `Controls/MathParagraphView.cs`,
`Presentation/PassdownInclusionSummary.cs` (new), `Presentation/OperationsDashboardPresentation.cs`,
`ViewModels/AssociateViewModel.cs`, `ViewModels/PlacementRowViewModels.cs`, `Views/AssociateView.axaml`,
`Views/DashboardView.axaml`, `Views/PlacementView.axaml`, `Themes/PassdownStyles.axaml` (all under
`src/Carowinds.Passdown.Desktop/`).
Tests: `Phase42APassdownInclusionSummaryTests.cs` (new), `Phase42AUxCorrectionsTests.cs` (new),
`Phase15ERealWindowLayoutTests.Phase42A.cs` (new, run-alone partial), `Phase31DPassdownPreferencesTests.cs`,
`Phase33PreviewWindowTests.Phase37FWeatherOutlook.cs`.
Tools: `tools/visual-fixtures/Program.cs`, `tools/visual-fixtures/Phase40Fixtures.cs`.
Docs: this record, `AGENT_BUILD_SPEC.md` (§8, §12, §24A.13 — Phase 42A hunks only),
`docs/architecture/desktop-ui.md`, `docs/architecture.md` (one pointer paragraph — Phase 42A hunk only).

## 8. Tests

- `Phase42APassdownInclusionSummaryTests` (11): counts equal what the real QuestPDF preview prints (PdfPig text) —
  defaults off; Season Passes count only included new-purchase prices (Silver excluded, Platinum renewal-only,
  Diamond membership, Prestige unavailable), product include on/off, section switch off; renewal/membership/unavailable
  never count even when included; an overridden price still counts and prints the override; Shows switch, single
  select, Select all, switch off keeps the selection, Clear; restored draft with a show no longer scheduled; restored
  draft summarized on load with no edit; date change never shows the previous date's counts; no count while not
  loaded; summaries change nothing saved; cost bound.
- `Phase42AUxCorrectionsTests` (14): Dashboard summary plain/formula/malformed (4 inputs)/text changes, Narrator
  name; `MathParagraphView` line limit; math-aware truncation; Dashboard markup; `copyError` defined once in shared
  styles and still used by the three views; Week conflict automation name and row height (and back when resolved);
  clean closure has no label; Week markup.
- `Phase15ERealWindowLayoutTests.Phase42A` (6, run alone): Dashboard formula drawn in the card in the theme colour
  (Light/Dark); copy-error line colour (Light/Dark); Placement save failure status line is the error colour; Week label
  under the names, inside the cell, amber kept, none for a clean closure.
- Updated with equivalent or stronger assertions: `Phase31DPassdownPreferencesTests.ShowsInclusionText_SaysWhetherTheSectionPrints`
  (the "on" text now must say why nothing prints and be a warning; off restores the original sentence);
  `Phase33PreviewWindowTests.WeatherOutlookCheckbox_SitsDirectlyBelowShows…` ("directly below Shows" is measured from
  the Shows choice — checkbox plus its new caption — which must contain the checkbox; nothing else may sit between).

## 9. Validation

| Check | Result |
|---|---|
| Clean Release build (`--no-incremental`, `CarowindsPassdown.slnx`) | 0 warnings, 0 errors |
| Domain / Application / Infrastructure / Documents (`Category!=LiveSmoke`) | 504 / 1,608 / 1,558 / 715 passed, 0 failed |
| Ui mixed (six real-window classes excluded) | 2,348 passed (2,323 + 25), 0 failed |
| Run-alone classes, each alone | OperationsCalendarView 35, Phase15ERealWindowLayout 171 (165 + 6), RealWindowStartupTiming 2, SpellCheckNavigationLifecycle 7, Phase21DMathEditorWindow 4, Phase33PreviewWindow 63 — all passed |
| Repository guards | 31 passed, 0 failed |
| Total | **7,015** deterministic tests (6,984 + 31 new), 0 failed |
| Windows validation | NOT EXECUTED when this record was written; owner acceptance recorded later (§21) |

Notes: the first full run reported one guard failure (`RelativeMarkdownLinks_Resolve`) only because the architecture
docs already linked this record before it was written; it passed once the record existed, and the Infrastructure
partition was rerun in full (1,558 passed). During that rerun an unfiltered `dotnet test` of Infrastructure also ran the
18 opt-in `LiveSmoke` tests once (plain read-only GETs of official Carowinds pages; nothing saved). They are not part of
the deterministic total and are not claimed as validation.

## 10. Visual verification (Mac headless; not Windows evidence)

Captured with `tools/visual-fixtures`, one process per scenario, into `artifacts/review/phase42a-ux/screens/`
(ignored): new scenarios `P42A-Choices`, `P42A-ChoicesNoShows`, `P42A-ChoicesPassesOff`, `P42A-ShowsPageNone`,
`P42A-ShowsPageSome`, `P42A-DashboardMath`, `P42A-PlacementError`, `P42A-MorningMessageError`, `P42A-WeekConflict`;
recaptured `Associate-PassdownChoices`, `Associate-ShowsPage-Off`, `Dashboard35E-Typical`, `P40-Week`, `P40C-Day`;
Light and Dark at 1280×860, and 960×640 for Choices, Dashboard math, Week conflict, Shows page and Placement error.
Inspected against the Phase 42 baselines:

- Overview: captions under Season Passes and Shows match the live preview ("2 of 5 shows will print." with 2 shows
  in the PDF; "3 Season Pass prices will print." with Silver, Gold, Prestige in the PDF; Off states). Weather Outlook
  still directly below Shows. Rows with a caption are taller; nothing clipped at 960 px.
- Shows page with none selected: "No shows are selected, so the Shows section won't print…".
- Dashboard: "If Fury drops 325 ft, how long is the free fall? t = √(2h/g)" drawn formatted, Light and Dark; at 960 px
  two lines then an ellipsis after the last word. The card is ~15 px taller at 1280 px because formula lines are
  taller than text lines.
- Placement and Morning Message: Copy Picture's real off-Windows message ("Copying the placement picture works on
  Windows.") in the error colour (before: secondary grey).
- Week: "Closed · assigned" under the names in every conflict cell (the fixture's park-closed dates and the seeded
  Waterpark Gate conflict); clean closures show only "Closed".
- Geometry unchanged versus Phase 42: Week horizontal scroll 542 px, Day 14 px (UX-04, deferred), no new overflow.

## 11. Accessibility

Every new state is text (not colour alone); captions are Narrator names / help text with polite live regions; the
Dashboard formula has the typed text as its name; the Week label has a full Narrator name with location, date and
reason. Contrast of new text ≥ 4.5:1 in both themes (captions 7.39:1 / 7.97:1 on the section background; Week label
5.28:1 / 6.74:1). Focus order and keyboard paths unchanged (verified by the Weather Outlook keyboard test and the
existing Week keyboard tests). Not verified with Narrator on Windows.

## 12. Performance

UX-01 refresh: one `AssociatePassdownDocumentModelBuilder.Build` per editor change (pure formatting; a test bounds the average below 5 ms; not profiled on Windows). UX-02: renderer loaded off the UI thread once per process; layouts use the renderer's
existing 64-entry cache. UX-05: one `Any(IsConflict)` per row re-measure. No startup work added.

## 13. Compatibility

No schema, draft, preference, Personal Sync, retrieval, rule or PDF change; older drafts load as before. Public
constant `AssociateViewModel.ShowsIncludedText` was removed (it was the misleading sentence; only one test used it).

## 14. Observations outside scope (not changed)

- The Shows page status line combines `overviewCaption` with `fieldWarning`; the view-level `overviewCaption` colour
  wins, so the warning colour has never shown there (before or after). The text now carries the meaning. Reported,
  not changed.
- On the fixture's Week, every park-closed date with names is a conflict, so many cells show the new label — that is
  the existing rule, made visible.
- No new P0/P1 defect found.

## 15. Windows LOCALTEST package

| Item | Value |
|---|---|
| Label | `RC16-Phase42A1-LOCALTEST` (new folder; every earlier package untouched) |
| Built from | `92680d6` (all Phase 42A source and tests) plus the uncommitted Phase 41B working tree; this record is committed afterwards and changes no app source |
| Version shown in the app (About) | `0.1.0-rc.16-LOCALTEST.phase42a1` (assembly informational version `0.1.0-rc.16-LOCALTEST.phase42a1+92680d623babbcab154183cbe543faa2067e1b47`) |
| ZIP | `artifacts/local-test/RC16-Phase42A1-LOCALTEST/LOCAL-ONLY-RC16-Phase42A1-LOCALTEST-win-x64.zip` |
| SHA-256 | `f5fe952f6e159ab44bb12397cb86ff8efbff22bb92385d44934b6431f84b0cb4` |
| Size | 77,427,758 bytes (73.8 MB), 308 files (164.8 MB uncompressed) |
| Command | `pwsh` 7.6.10: `Build-PortableRelease.ps1 -LocalTestLabel RC16-Phase42A1-LOCALTEST -LocalTestVersion 0.1.0-rc.16-LOCALTEST.phase42a1` |

Checks: the script's release-content validation passed for the staging folder and the ZIP (308 files). With
`CAROWINDS_RELEASE_ZIP` set to this ZIP, the `RealReleaseZip` test and the repository guards: 32 passed, 0 failed. The
ZIP lists no database, WAL/SHM, draft, sync, key, certificate, credential, test or fixture-harness file. The sorted
SHA-256 listing of all 8,555 files under `artifacts/releases` and `artifacts/local-test`, excluding the new folder, is
identical before and after the build (RC.15 assets and every earlier LOCALTEST unchanged). Unsigned, local-only, not a
release; the source `<Version>` is not bumped.

## 16. Owner Windows acceptance checklist

Extract the ZIP to a new folder and run `Carowinds.Passdown.Desktop.exe`; About should show
`0.1.0-rc.16-LOCALTEST.phase42a1`. Use a date with a show schedule and Season Pass prices (Check Online for it first if
needed; selecting a date never retrieves).

1. **Overview ▸ Include in Passdown, Season Passes.** Turn it off: the caption reads "Off — Season Pass prices won't
   print." Turn it on: "N Season Pass prices will print." Compare N with the Season Passes rows in the live preview.
2. In **Products & Pricing**, untick one Season Pass. Expected: the caption's N drops by one and that pass leaves the
   preview. Untick all: "On, but no Season Pass prices will print — include them in Products & Pricing." Renewal
   offers and memberships are never counted.
3. **Shows.** Turn the switch off: "Off — Shows won't print." Turn it on with nothing selected: "On, but no shows are
   selected — Shows won't print…". Tick shows, then **Select all**, then **Clear**: the caption ("N of M shows will
   print.") and the preview agree each time.
4. **Shows page.** The line under the header says how many selected shows will print, or why none will; the old
   "Selected shows print on the Passdown." never appears with nothing selected.
5. Change the date and come back. Expected: the captions describe the date on screen, never the previous one; a
   restored draft shows its counts without any edit.
6. Weather Outlook still sits directly below Shows (and its caption) and toggles with Tab/Space as before.
7. **Dashboard.** With a Daily Feature containing math (e.g. `If Fury drops \(325\) ft, how long is the free fall?
   \(t = \sqrt{\frac{2h}{g}}\)`), the Daily Feature card shows the formula formatted, in Light and Dark; plain text and a
   broken formula (e.g. `\(\frac{1}{`) show as typed. A long one ends with "…" after two lines.
8. **Placement and Morning Message errors.** Trigger a copy failure (or any error status). Expected: the status line is
   red (error colour) in Light and Dark, as Passdown's already was.
9. **Placement ▸ Week.** For a location closed that date (rule, exception or park closed) that still has names, the
   cell reads "Closed · assigned" under the names on amber; a closed location with no names shows only "Closed". Names
   are never covered. Resolve it from the cell's menu: the label disappears and the row shrinks back.
10. **Narrator** (optional): the Overview captions are read with each checkbox; the Week label is read as "<Location>,
    <date>: closed but has names assigned…"; the Dashboard formula is read as typed.
11. Report anything that looks clipped, misaligned or wrong at your usual window size and scaling.

## 17. Documentation maintenance

**Product specification:** Updated

`AGENT_BUILD_SPEC.md` §8 (Dashboard Daily Feature formulas), §12 (print summaries), §24A.13 (Week "Closed ·
assigned"), each marked owner-approved 2026-12-11, implemented locally, not released. Authorization: the Phase 42A
brief.

**Architecture documentation:** Updated

`docs/architecture/desktop-ui.md` (Phase 42A paragraph and record link), `docs/architecture.md` (pointer paragraph).
Reviewed with no change required: dependencies and project references (Desktop already referenced Documents), DI
registrations, persistence, schemas, sync, retrieval/cache, PDF/printing (`MathParagraphView` gains an optional line
limit only; no generator change), startup/shutdown, threading (one thread-pool font load, result posted to the UI
thread), configuration, security/release, retired components.

## 18. Known limitations and follow-ups

- Windows rendering, Narrator and DPI not validated (owner checklist §16).
- On the Dashboard a formula's fraction is small at the card's 11.5 px; the full formula is in the Passdown.
- Deferred audit findings remain deferred (§1).

## 19. Commits

Local only, on `feature/admissions-placement`, each staged by exact path (or by hunk where a file also holds Phase 41B
edits):

| Commit | Content |
|---|---|
| `10439c3` | UX-03 shared `copyError` style |
| `7c78092` | UX-02 Dashboard Daily Feature math |
| `ada86cd` | UX-01 print summaries, with its tests and the two updated tests |
| `70247c7` | UX-05 Week "Closed · assigned" |
| `92680d6` | Tests and visual-fixture scenarios for UX-02, UX-03, UX-05 (package source) |
| (this commit) | This record, `desktop-ui.md`, and the Phase 42A hunks of `AGENT_BUILD_SPEC.md` and `docs/architecture.md` |

## 20. Git and release state

Nothing pushed, merged, tagged, signed or published; RC.15 assets untouched; the source version is not bumped. The
Phase 41B changes remain uncommitted in the working tree; the Phase 38A audit report remains staged (it was unstaged
while the Phase 42A commits were made and re-staged unchanged, blob `f15de379`); the Phase 42 audit document remains
uncommitted (its two status lines were corrected, §2). Captures are under the ignored `artifacts/review/phase42a-ux/`.
Awaiting owner Windows acceptance (§16) before any push, merge or RC.16 preparation.

## 21. Owner Windows acceptance (added 2026-12-11, RC.16 close-out)

Owner report for `RC16-Phase42A1-LOCALTEST` (SHA-256 `f5fe952f6e159ab44bb12397cb86ff8efbff22bb92385d44934b6431f84b0cb4`,
re-verified on disk and equal to §15): "everything works". Recorded as **overall owner acceptance** of Phase 42A
(UX-01, UX-02, UX-03, UX-05). The §16 checklist was not reported item by item. Not evidenced and not claimed: Windows
Narrator / screen-reader checks, exact display-scaling measurements and printing benchmarks. Recorded in the RC.16 development close-out (`docs/rc16-development-closeout.md`).
