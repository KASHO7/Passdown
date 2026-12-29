# Phase 43B — Morning Message typography refinement

**Status:** implemented and automatically validated on macOS; Windows LOCALTEST package built;
**refined by Phase 43B2 (§17); the 43B2 package was accepted by the owner on Windows on 2026-12-19, overall (§17.9).** §1–§16 record
Phase 43B as delivered; where they differ, §17 is current. Targets RC.17 (not versioned, not released). Placement synchronization and
Placement Insights have not started.

| Item | Value |
|---|---|
| Authority | Owner brief "Phase 43B — Morning Message Typography Refinement" (2026-12-19) |
| Starting point | `feature/placement-insights` at `a6dcb4c`, clean apart from the untracked Phase 38A audit document |
| Source commit | `dbcc72d` (this record is completed in a later commit that changes no source) |
| RC.16 | unchanged: tag `v0.1.0-rc.16` → `50b908d`; source `<Version>` stays `0.1.0-rc.16` |
| Phase 43A | owner-accepted on Windows overall ("it works"); recorded in its own record, §15 |

## 1. Owner feedback

The Morning Message has too much black bold text. The owner wants a cleaner, lighter, more professional look without
decoration, with headings that are still easy to find.

## 2. How it worked before

`MorningMessageBuilder` makes one `MorningMessageDocument`. From it:

| Output | Renderer | Emphasis before |
|---|---|---|
| Copy Formatted (HTML half) | `MorningMessageHtmlRenderer` → `IFormattedClipboardWriter` (Windows CF_HTML) | explicit `<b>` on the greeting (18 pt), every heading, every price category **and every "Label:"** |
| Copy Formatted (plain half), Copy Plain Text | `MorningMessagePlainTextRenderer` | none |
| Preview in the app | the same plain text in one `SelectableTextBlock` | none — it never showed what Teams shows |

## 3. Cause of the excess bold

One rule in `MorningMessageHtmlRenderer`: any line with a label wrapped the label in `<b>`. Operations (hours, gates,
attendance, pre-solds, ERT, weather) and every ticket price are label lines, so they formed two solid blocks of black bold,
and the real headings between them did not stand out. It was not an application style, an inherited weight, the clipboard
writer or Teams adding bold.

## 4. Typography decisions

| Element | Before | Now |
|---|---|---|
| Greeting | bold, 18 pt | unchanged |
| DAP/Placement, Daily Admission, Fast Lane headings | bold | unchanged |
| Tentative Break Plan / Reminders / OD Notes headings | bold, coloured | unchanged |
| Break Plan locations ("Admission One:") | bold green | unchanged (note below) |
| Park Hours, Avenue, North Gate, Projected Attendance, Pre-solds, ERT, Weather labels | bold | **regular** |
| Ticket and Fast Lane product names | bold | **regular** |
| Values, typed text, bullets | regular | unchanged |
| "Some prices could not be re-verified" note | italic | unchanged |

- **Break Plan locations stay bold.** They are green, not black, and are what people scan for. That green has only a 2.7:1
  contrast on white, so regular weight would make it harder to read. If the owner wants them lighter too, the colour should
  change with the weight.
- **Typed warnings** ("WARNING: …") were never bold, because typed text carries no formatting. They keep their words and place.

Bold pieces in the copied message: typical 20 → 9, busy 23 → 12, minimal 7 → 1.

## 5. Preview and clipboard consistency

The preview now shows the same bold and italic as the copied message. Because the old preview had no bold at all, **the
preview gains bold headings while the Teams message loses bold labels**; the "less bold" comparison belongs in Teams.

`RenderRuns` returns the plain text split by emphasis, and `Render` is those runs joined, so preview and plain text cannot
differ in words. `IsLabelBold` on a line decides label weight for both the runs and the HTML. The preview keeps the theme's
text colour, so headings appear bold but not coloured there, and the greeting is not enlarged.

For all six fixture messages the plain text is byte-identical before and after, and the HTML is identical once `<b>` tags are
ignored: same words, order, line breaks, section gaps, colours, escaping and embedded placement picture.

## 6. Before-and-after evidence (local, ignored, not committed)

`artifacts/review/phase43b-morning-message/` — synthetic data only:

- `compare-<message>-pasted-Light|Dark.png`: before (left) and after (right) of the exact copied HTML, opened in desktop
  Chrome with Teams-like colours. **Not Teams.**
- `compare-<message>-preview-Light|Dark.png`: the app's preview before and after.
- `before/`, `after/`: full captures, HTML and plain text.

Messages: `Typical`, `Busy` (also at 960×640), `Minimal`, `LongNotes`, `Warnings`, `Placement`, each in Light and Dark. One
process per scenario, as the harness requires. No clipping or horizontal overflow was reported.

## 7. Source changes

| File | Change |
|---|---|
| `Documents/MorningMessage/MorningMessageDocument.cs` | `MorningMessageLine.IsLabelBold`; `MorningMessageEmphasis`, `MorningMessageTextRun` |
| `Documents/MorningMessage/MorningMessageBuilder.cs` | Break Plan labels set `IsLabelBold` |
| `Documents/MorningMessage/MorningMessageRenderers.cs` | `RenderRuns`; HTML label weight follows `IsLabelBold` |
| `Desktop/ViewModels/MorningMessageViewModel.cs` | `PreviewRuns` beside `PreviewText`, from one render |
| `Desktop/Controls/MorningMessagePreviewBlock.cs` | new: selectable preview text with bold/italic runs |
| `Desktop/Views/MorningMessageView.axaml` | uses it; Copy Formatted help text describes the new look |
| `tools/visual-fixtures` | `P43B-*` scenarios (review tool only, never packaged) |

No package, DI, settings, schema, storage, sync, clipboard-format or Placement picture change.

## 8. Accessibility observations

- Text colours are unchanged, so contrast is unchanged. The preview uses the theme's text colour in Light and Dark.
- Headings are marked by weight and by their own line, not only by colour.
- Accessible names, Tab order and Escape are unchanged. One help text was reworded to stay true.
- Existing limitation, unchanged: the copied headings' fixed colours measure 2.7–4.0:1 on white.
- Narrator and Windows accessibility were not tested.

## 9. Regression tests

Six new tests; two existing assertions that required a bold "Park Hours:" now require the regular-weight line.

- `MorningMessageBuilderTests` (4): the complete list of bold text, identical in HTML and preview; heading colours and
  greeting size; warning emphasis, words and escaping; preview runs equal the plain text for normal, empty and
  200-bullet messages.
- `MorningMessageViewModelTests` (1): the preview control's bold runs equal the copied HTML's, selecting all gives the plain
  words, edits update it, and the view is bound to it.
- `Phase15ERealWindowLayoutTests` (1): type "Pa", click the full name, leave, return, save again; the picture in the copied
  Morning Message is byte-identical to one drawn with the full name. This closes a gap in Phase 43A's tests.

Checked by temporarily undoing each fix: bold labels restored → the typography tests fail; the Phase 43A guard disabled → the
picture test fails.

## 10. Performance (Mac measurements, not Windows evidence)

Average over 3,000 renders:

| Message | Plain text / preview, before → after | HTML, before → after |
|---|---|---|
| 6 bullets | 1.1 → 2.3 µs | 3.8 → 3.6 µs |
| 200 bullets | 20.5 → 18.9 µs | 10.6 → 5.3 µs |

No meaningful change. The preview is rebuilt at the same moments as before. No font, network, startup or extra clipboard
work was added. On-screen layout time of the styled preview was not measured separately.

## 11. Full validation (macOS, Release, `Category!=LiveSmoke`)

| Partition | Passed |
|---|---|
| Domain | 517 |
| Application | 1,608 |
| Infrastructure | 1,558 |
| Documents | 719 (+4) |
| UI mixed | 2,349 (+1) |
| OperationsCalendarViewTests | 35 |
| Phase15ERealWindowLayoutTests | 184 (+1) |
| RealWindowStartupTimingTests | 2 |
| SpellCheckNavigationLifecycleTests | 7 |
| Phase21DMathEditorWindowTests | 4 |
| Phase33PreviewWindowTests | 63 |
| **Total** | **7,046**, 0 failed, 0 skipped (baseline 7,040; +6) |

Repository guards: 31/31. Release build (`--no-incremental`): 0 warnings, 0 errors. Memory watchdog (test host > 3 GB) never
fired. Live official-site tests were not run.

The first Infrastructure run had one failure, `RelativeMarkdownLinks_Resolve`: the architecture page linked to this record
before the file existed. The whole partition was rerun after the file was created and passed.

## 12. Windows LOCALTEST package

| Item | Value |
|---|---|
| Label | `RC17-Phase43B1-LOCALTEST` (new folder; includes the Phase 43A repair) |
| Built from | `5a0f3f3` (same source as `dbcc72d`), clean apart from the untracked Phase 38A audit document (not packaged) |
| Version shown in About | `0.1.0-rc.17-LOCALTEST.phase43b1` (read back from the packaged binaries) |
| ZIP | `artifacts/local-test/RC17-Phase43B1-LOCALTEST/LOCAL-ONLY-RC17-Phase43B1-LOCALTEST-win-x64.zip` |
| SHA-256 | `96b8f0afb42343209928ef5348d25068c3450db472566b5fac4da58afbf5a263` |
| Size | 77,435,738 bytes (73.8 MB), 308 files (164.8 MB uncompressed) |
| Command | `pwsh` 7.6.10: `Build-PortableRelease.ps1 -LocalTestLabel RC17-Phase43B1-LOCALTEST -LocalTestVersion 0.1.0-rc.17-LOCALTEST.phase43b1` |

Release-content validation passed for the folder and the ZIP. `RealReleaseZip` on this ZIP plus the guards: 32 passed. The file
list has no database, employee, roster, placement, draft or sync data, key, credential, Claude file or test tool. All 9,690
earlier files under `artifacts/releases` and `artifacts/local-test` are hash-identical before and after. Unsigned, local-only,
not a release.

## 13. Owner Windows acceptance checklist

Extract the ZIP to a new folder on the disposable test account and run `Carowinds.Passdown.Desktop.exe`; About should show
`0.1.0-rc.17-LOCALTEST.phase43b1`. Use made-up names and notes. Use Teams **on the same Windows computer**, in a private chat
with yourself.

1. Passdown → Actions → **Morning Message…**: the preview opens with bold headings and regular text.
2. Add two Break Plan lines (`Admission One: Test A 3:15 covered by Test B`), a few `- ` reminders and an OD note.
3. **Copy Formatted** and paste into Teams: hours, attendance and ticket names are no longer bold. Clearly less black bold than before.
4. In Teams, the greeting, headings and green break locations are still bold and easy to find.
5. Dates, hours, prices and notes are easy to read.
6. Type a reminder starting with `WARNING:`; it is still easy to notice. The unverified-prices note, if present, is still italic.
7. Nothing is missing: compare the Teams message with the preview.
8. With a placement for the date, the placement picture looks the same as before.
9. **Copy Plain Text** into Notepad: same words, no formatting.
10. Switch Light and Dark: the preview is readable in both.
11. Paste a long set of OD Notes: the preview scrolls and nothing is cut off.
12. Phase 43A: in Placement type "Pa", click the full name, leave and return; the full name is still there and in the picture.

Report "works" or the step that differs.

## 14. Remaining limitations

- Windows clipboard and real Teams paste are not verified; Teams may apply its own spacing.
- In the copied HTML there is no blank line between Daily Admission and Fast Lane (plain text and preview have one). This
  existed before and was left alone because the brief preserves section spacing.
- The preview does not show the copied headings' colours or the larger greeting.

## 15. Next approved workstream (recorded, not started)

Owner request: synchronize Admissions Placement between computers, because separate local assignments are inconvenient.

**Phase 43C — Admissions Placement Personal Sync Architecture and Safety Planning** will investigate: existing Personal Sync
architecture; daily and historical Placement records; Admissions roster; employee role classifications; custom locations;
location operating rules; manual closures; cross-device conflicts; offline changes; assignment clearing and deletion; migration
of existing local data; older application compatibility; employee information privacy; future Placement Insights compatibility.

These are investigation topics, not authorization to implement. Scope, data formats and conflict policy need separate owner
approval. Until then the specification's rule that Placement and the roster are never synchronized (§24A) stands.

## 16. Product specification and architecture review

**Product specification:** Updated — 43B: §24.6 (which text is bold; what the preview shows). 43B2: §24.6 (operations labels, break times) and §24.4 item 4 (no pricing note in the message). Authority: the two owner briefs.

**Architecture documentation:** Updated — `docs/architecture.md`, `docs/architecture/desktop-ui.md`, `docs/architecture/pdf-and-printing.md`. Reviewed, no change: dependencies, DI, persistence (schema 18, sync envelope 1, draft 4, snapshot 2, local JSON version 1), retrieval, lifecycle, security, packaging.

## 17. Phase 43B2 — selective emphasis and break times

Owner brief "Phase 43B2 — Morning Message Selective Emphasis and Break Time Formatting" (2026-12-19), after reviewing 43B.
Starting point `70a4767`. Source commit: `60830d1`.

### 17.1 Changes

| Request | Result |
|---|---|
| Bold operations labels | Park Hours, Avenue, North Gate, Projected Attendance, Pre-solds, ERT and Weather labels are bold again; values stay regular. Ticket names and prices stay regular. |
| Remove "Some prices could not be re-verified today; they are the last confirmed official prices." | Gone from the preview, the formatted copy and the plain text, with no gap. Nothing else about prices changed. |
| Coloured break times | Bold purple in the formatted copy and the preview. Location stays bold green; names and "covered by" stay regular. Times appear exactly as typed. |

**How a break time is found.** The brief asks for styling of the structured value, not a broad pattern. There is no structured
value: the Break Plan is typed text. Adding one would change the stored format and the editor, which is out of scope. The
builder instead uses a narrow rule, on Tentative Break Plan lines only: a whole clock time (`3:15`, `4:30 - 5:30 PM`) on a line
that starts with a location, or, without a location, a time directly followed by "covered". Numbers such as `1270`, `2-3`,
`$4:50` and `25:10`, and sentences such as "All breaks end before the 6:00 parade", are not coloured. Limits: every clock time on
a line with a location is treated as a break time; bulleted Break Plan lines are not coloured (they never had a location style); a
time typed without a colon ("315") is not recognised.

**Notice beside the preview.** The small app text under the preview ("Some prices are the last confirmed official prices (not
re-verified today).") remains. It is a different sentence, is never copied, and tells the sender before posting.

### 17.2 Contrast

| Where | Colour | Contrast |
|---|---|---|
| Preview, Light (white) | `#8054B3` | 5.5:1 |
| Preview, Dark (`#2B3038`) | `#B794E0` | about 5.3:1 |
| Copied message on white | `#8054B3` | 5.5:1 |
| Copied message on a dark background (`#292929`, assumed for dark Teams) | `#8054B3` | **2.7:1** |

Copied HTML carries one fixed colour and cannot follow the reader's Teams theme. For readers using dark Teams the purple may be
dim, although bold. No single purple reaches 4.5:1 on both. A middle purple such as `#9A6FD0` would give about 3.8:1 on both; the
owner's suggested colour was kept. To be judged in real Teams.

### 17.3 Evidence (local, ignored, not committed)

`artifacts/review/phase43b2-morning-message/`, synthetic data: `compare-<message>-pasted-Light|Dark.png` (the exact copied HTML in
desktop Chrome, **browser evidence, not Teams**), `compare-<message>-preview-Light|Dark.png`, and full captures, HTML and text in
`before/` and `after/`. Messages: `Typical`, `Busy` (also 960×640), `NoPrices`, `NoBreaks`, `PartialBreaks`, `Placement`. All
except `NoPrices` use previously verified prices. Plain text differs only by the removed sentence; the embedded placement picture
is byte-identical.

### 17.4 Tests

- Documents (+11): ten break-line cases; times elsewhere and escaping. Existing cases now require the bold operations labels, the
  exact list of emphasised text in copy and preview, and no pricing note or gap in any output while the app's notice remains.
- UI (+2): purple contrast in both themes. The preview test also covers the break-time colour and a theme switch.
- Real window (+3): **Placement's own Copy Picture** after typing "Pa" and clicking the full name, for Opening, Closing and Breaker
  fields. This closes the gap noted in the Phase 43A record. All three fail with the 43A guard disabled.
- The two old assertions about the pricing note were replaced by the stricter "absent everywhere" test, as the owner decided. No
  pricing code changed; the existing Dashboard, Calendar, Products, PDF and Price History tests pass unmodified.

### 17.5 Validation

macOS, Release, `Category!=LiveSmoke`:

| Partition | Passed |
|---|---|
| Domain | 517 |
| Application | 1,608 |
| Infrastructure | 1,558 |
| Documents | 730 (+11) |
| UI mixed | 2,351 (+2) |
| OperationsCalendarViewTests | 35 |
| Phase15ERealWindowLayoutTests | 187 (+3) |
| RealWindowStartupTimingTests | 2 |
| SpellCheckNavigationLifecycleTests | 7 |
| Phase21DMathEditorWindowTests | 4 |
| Phase33PreviewWindowTests | 63 |
| **Total** | **7,062**, 0 failed, 0 skipped (baseline 7,046; +16) |

Repository guards: 31/31. Release build (`--no-incremental`): 0 warnings, 0 errors. Memory watchdog never fired. Live
official-site tests were not run. The first Infrastructure run failed one guard because this record repeated its status lines;
they were merged and the whole partition was rerun.

### 17.6 Windows LOCALTEST package

| Item | Value |
|---|---|
| Label | `RC17-Phase43B2-LOCALTEST` (new folder; includes Phase 43A and 43B) |
| Built from | `0466dd5` (same source as `60830d1`), clean apart from the untracked Phase 38A audit document (not packaged) |
| Version shown in About | `0.1.0-rc.17-LOCALTEST.phase43b2` (read back from the packaged binary) |
| ZIP | `artifacts/local-test/RC17-Phase43B2-LOCALTEST/LOCAL-ONLY-RC17-Phase43B2-LOCALTEST-win-x64.zip` |
| SHA-256 | `9ff4a2844220ddc2bf7f680f237fcd9221cc8abf34e2430b69cf2477e3432e0a` |
| Size | 77,445,868 bytes (73.9 MB), 308 files (164.8 MB uncompressed) |

Release-content validation passed for the folder and the ZIP. `RealReleaseZip` plus the guards: 32 passed. The file list is the
same 308 names as the reviewed 43B1 package: no database, employee, draft or sync data, key, Claude file or test tool. All 10,256
earlier artifact files are hash-identical before and after. Unsigned, local-only, not a release.

### 17.7 Owner Windows acceptance checklist (replaces §13)

About should show `0.1.0-rc.17-LOCALTEST.phase43b2`. Use made-up data, the disposable test account, and Teams on the same Windows
computer in a private test chat.

1. Passdown → Actions → **Morning Message…**. Add Break Plan lines such as `Admission One: Test A 3:15 covered by Test B`.
2. **Copy Formatted**, paste into Teams: Park Hours, Avenue, North Gate and the other operations labels are bold.
3. Their values (times, numbers) are regular weight.
4. Ticket names and prices are regular; Daily Admission and Fast Lane headings are bold.
5. The "Some prices could not be re-verified today…" sentence is gone, with no odd gap.
6. Break times are purple and easy to see. If you can, also look with Teams in dark mode (§17.2).
7. Break locations are still green; employee names are easy to read.
8. The placement picture looks the same as before.
9. Price warnings still appear where they did before: Products, Dashboard, Calendar and the PDF.
10. The preview looks right in Light and Dark.
11. Phase 43A: in Placement type "Pa", click the full name, leave and return; the full name stays, and **Copy Picture** shows it.

### 17.8 Review

Product specification and architecture status for both subphases is in §16. 43B2 updated the same architecture pages and changed no
dependency, DI registration, schema, storage, sync, retrieval or packaging.

Placement Sync and Placement Insights remain unimplemented. Phase 43C architecture planning is next (§15).

### 17.9 Owner Windows acceptance

2026-12-19, reported in the Phase 43C brief: **"it works"**. This is overall acceptance of Phase 43B2. Individual checklist items
(§17.7), dark Teams contrast (§17.2), Narrator and display scaling were not reported separately and are not claimed.
