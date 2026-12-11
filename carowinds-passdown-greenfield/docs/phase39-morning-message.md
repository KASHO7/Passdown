# Phase 39 — Morning Message (team-lead Teams message)

## Decision and baseline

| Item | Value |
| --- | --- |
| Approval | Product owner, 2026-12-10, in conversation: approved a new Morning Message for team leads (OD Notes, weather line, formatted Teams copy) built on its own branch, then approved the plan below ("Go ahead"). |
| Branch | `feature/morning-message-v2`, created from local checkpoint branch `checkpoint/pre-morning-message-v2` |
| Source baseline | `36fe3e7` (Merge origin/main into feature/passdown-redesign) |
| Dirty-tree caveat | `docs/phase38a-github-repository-file-audit.md` was already staged (unrelated Phase 38A work) and is not part of this phase |
| Version | `0.1.0-rc.15` unchanged (RC.15 is published; nothing was bumped, tagged, pushed or published) |
| Schemas | SQLite 18, Draft 4, Snapshot 2, Sync 1 — all unchanged; no migration |

### Why formatted copy is expected to work now

The retired Phase 29–30 Builder was rolled back because formatted copies "kept losing bold" on the Windows test VM.
Owner tests on 2026-12-10 (scripts outside the app) showed the cause was the test setup: the owner copied inside the
VMware VM and pasted into Teams on the Mac host, and VMware's shared clipboard carries plain text only. Evidence:

- Mac: a script writing `public.html` + plain text to the pasteboard pasted into Teams with bold, colours and bullets (both `<b>` tags and inline-style bold).
- Windows VM: a script writing CF_HTML + CF_UNICODETEXT with direct Win32 calls, pasted into a Chromium paste-target page in the same VM, delivered `text/html` ("HTML received").
- Pasting into Notepad shows no formatting by design and is not evidence either way.

Still unverified: the app's own Windows build → Teams **on the same Windows computer** (checklist below).

## Scope implemented

Spec: `AGENT_BUILD_SPEC.md` §4.1, §4.3, §4.4, §22.14 and §24 (updated in this change).

- Associate → Actions → **Morning Message…** opens an overlay (not a navigation section). The three Copy for Teams actions are unchanged.
- Sections in fixed order: Greeting; Operations (hours, gates, attendance, pre-solds, ERT — same wording as Copy for Teams — then Weather); DAP/Placement heading and note; Daily Admission + Fast Lane prices (PDF-selected, PDF prices, unverified-price note); Tentative Break Plan (bold green labels before the first ": "); Reminders; OD Notes. Empty sections are left out; preview notices explain omissions.
- Weather line: the PDF's NWS outlook summary for the open date and park hours, from cached weather only, with source and issue time; left out when none; own remembered on/off.
- **Copy Formatted** (HTML + same plain text; falls back to plain text and says so) and **Copy Plain Text**.
- Message-only text saved per date (60 dates) and preferences in `morning-message-v2.json` (local, never synced). The retired Builder's files and sync folder are untouched.

Out of scope (spec §24.8): placement grid, images in the message, section re-ordering, Daily Feature, sync.

## Implementation

| Layer | Files |
| --- | --- |
| Application | `MorningMessage/MorningMessageContent.cs` (content, preferences, `IMorningMessageStore`), `MorningMessage/IFormattedClipboardWriter.cs` |
| Documents | `MorningMessage/MorningMessageDocument.cs`, `MorningMessageBuilder.cs`, `MorningMessageRenderers.cs`; `Associate/AssociateTeamsTextFormatter.cs` exposes `OperationsSummaryLines` (output byte-identical) |
| Infrastructure | `Preferences/FileMorningMessageStore.cs`, `Clipboard/WindowsFormattedClipboardWriter.cs` (`CfHtmlPayload` + Win32 writer, Windows only) |
| Desktop | `ViewModels/MorningMessageViewModel.cs`, `Views/MorningMessageView.axaml(.cs)`, `Services/InMemoryMorningMessageStore.cs`; `AssociateViewModel` (owns `MorningMessage`, `OpenMorningMessageCommand`, closes it on date change), `AssociateView.axaml` (menu entry), `MainWindow.axaml` (overlay host), `App.axaml.cs` (DI) |
| Tests | `Documents.Tests/MorningMessage/MorningMessageBuilderTests.cs`, `Infrastructure.Tests/Preferences/FileMorningMessageStoreTests.cs` (+ `CfHtmlPayloadTests`), `Ui.Tests/MorningMessageViewModelTests.cs`; `Ui.Tests/MorningMessageRetiredTests.cs` updated (below) |

`MorningMessageRetiredTests` changes (approved behavior change, contract kept or strengthened): the three original Copy
outputs stay byte-identical; `IClipboardService` stays plain-text only; Personal Sync still has no Morning setting,
path or result; the type check now lists every retired Builder type by name (sync, composer, Teams renderers, native
clipboard, image picker) instead of any name containing "MorningMessage"; the markup checks now allow Morning Message
UI only in its own view, its single Associate menu entry and its shell host, and forbid a "Sync Morning" control everywhere.

## Validation

### Automated (macOS, not Windows validation)

Clean Release build (`--no-incremental`): 0 warnings, 0 errors. Deterministic partitions (`Category!=LiveSmoke`), 2026-12-10:

| Partition | Passed |
| --- | --- |
| Domain | 504 |
| Application | 1,531 |
| Infrastructure | 1,481 |
| Documents | 656 |
| UI mixed | 2,164 |
| OperationsCalendarViewTests | 35 |
| Phase15ERealWindowLayoutTests | 162 |
| RealWindowStartupTimingTests | 2 |
| SpellCheckNavigationLifecycleTests | 7 |
| Phase21DMathEditorWindowTests | 4 |
| Phase33PreviewWindowTests | 63 |
| **Total** | **6,609**, 0 failed (baseline 6,569 at 38C cleanup; +40 new) |

The first full run found six failures caused by this change and fixed in it: the weather guard's allow-lists (extended
with the approved Morning Message files and a new `MorningMessage_NeverReadsTheMonitorOrRequestsWeather` check), the two
Actions-menu order/count tests (new entry), the phase-record status-line format, and an edit to the preserved
`architecture-history.md` (reverted).

LOCALTEST package (local only, not a release): `artifacts/local-test/RC16-Phase39-LOCALTEST/LOCAL-ONLY-RC16-Phase39-LOCALTEST-win-x64.zip`,
displayed version `0.1.0-rc.16-LOCALTEST.phase39`, SHA-256 `d9d40c0be6bb693d2d24d303b5d49532fd7781b5b7c48f2446279aceff194b95`,
308 files, release-content validation passed.

### Windows checklist (pending — owner)

Use the LOCALTEST package on a Windows computer **where Teams is signed in on that same computer** (the VM's browser
Teams, or the work PC). Never copy in the VM and paste on the Mac.

1. Open Associate Passdown for today → Actions → Morning Message…. Hours, gates, attendance, ERT and prices match the Overview.
2. Weather line reads like `Weather: 41–52°F, Partly cloudy, Rain chance up to 20%` (no source, time or parentheses), or is absent with the "Weather is left out" note.
3. Type a Break Plan line (`Admission One: Name 3:15 covered by Name`), Reminders with `- ` bullets and an indented `  - ` sub-bullet, and OD Notes.
4. **Copy Formatted** → paste into a Teams chat box (do not send): bold labels, coloured headings, bullets and the sub-bullet survive.
5. **Copy Plain Text** → paste into Notepad: same words, no tags.
6. Close, reopen: typed text is still there. Change the Associate date: the overlay closes; the next date starts empty.
7. The three Copy for Teams actions still paste exactly as before.

### Owner-reported Windows result (2026-12-10)

The owner installed `RC16-Phase39-LOCALTEST` in the Windows VM, signed in to a test Teams account in that VM, and
reported that **Copy Formatted keeps its formatting when pasted into Teams on the same computer**. This is the owner's
report, not an itemised checklist run; checklist items 1–3 and 5–7 have no individual sign-off.

### Follow-up decision: weather line without source and time (2026-12-10)

After that test the owner asked to remove the parenthesised source and issue time from the weather line ("no need to
source and check time"). `MorningMessageBuilder.WeatherText` now returns only temperature, condition and rain chance.
This is a deliberate, recorded exception to spec §22.13 ("every weather value shows its NWS source and its time") for the
copied Teams line only; the app still labels the choice as an NWS forecast, and the PDF, Dashboard and Calendar are
unchanged. Spec §22.13, §22.14 and §24.5 updated. Re-run after the change: clean build 0 warnings/0 errors; Documents 657, Infrastructure 1,481, UI mixed 2,164 passed (Domain, Application and the run-alone window classes untouched by it; deterministic total 6,610). Rebuilt package: `artifacts/local-test/RC16-Phase39b-LOCALTEST/LOCAL-ONLY-RC16-Phase39b-LOCALTEST-win-x64.zip`, version `0.1.0-rc.16-LOCALTEST.phase39b`, SHA-256 `98da9423a1e3ed40e3293833bfffb3aa0318d7745a00b3c01d308a73cdd6da08`, 308 files, validation passed.

## Architecture and specification review

**Product specification:** Updated — §4.1, §4.3, §4.4, §22.14, §24; retired Builder requirements preserved as §24.9.

**Architecture documentation:** Updated — `docs/architecture.md` data-contracts line, `desktop-ui.md`, `data-and-persistence.md`, `personal-sync.md`, `domain-and-application.md`, `pdf-and-printing.md` (`architecture-history.md` is a preserved document and is not edited; this record is the history entry). Dependency direction unchanged (Application ports; Infrastructure and Documents implement/consume; Desktop composes). No change to schemas, sync, retrieval, PDF pipeline, finalization, startup, updater or packaging.

Security/privacy: message text is never logged; typed text is HTML-encoded in the formatted copy; the store is local-only and outside the sync folder.

## Status

Implementation and automated validation on macOS only. Windows validation, owner acceptance, merge and release are
pending. Nothing merged, pushed, tagged, signed or published.
