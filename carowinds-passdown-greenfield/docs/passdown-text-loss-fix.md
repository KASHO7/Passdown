# Passdown text loss and wrong-date correction

Authorized by the product owner on 2026-12-25: defects 1 to 3 first, then 4 to 7 and 8, which the independent reviews found. Merged into `main` on 2026-12-25 (PR #22, `107d9f0`). Released in RC.17 (`0.1.0-rc.17`, 2026-12-25; [record](releases/rc17-release-preparation.md)).
Reviewed source baseline: `4e35c84` (`main`). Checked on Windows by the owner on 2026-12-25, overall result only (see the last section).

## Defects

| | What the associate did | What happened |
|---|---|---|
| 1 | Check Online, then another date before it finished | The header showed the new date, the fields the old one. Typing was saved to the old date; Create PDF and Copy used the old date. An edit already waiting on the new date was saved together with the old date's values. |
| 2 | Typed while Check Online ran | The text disappeared when the check finished, unless autosave had just stored it. |
| 3 | Saved or removed Early Ride Time within 0.8 s of typing, or after "Save failed" | The unsaved text disappeared. |
| 4 | Saved or removed Early Ride Time while the next date was loading, or after a date had failed to load | It was stored for, or removed from, the newly selected date (or its month) instead of the date the panel was opened for. |
| 5 | Typed, then saved Early Ride Time while newer official data was waiting and autosave finished in between | The typed text left the screen, and the next edit overwrote it in the stored Passdown. |
| 6 | Pressed Close in the Early Ride Time panel while newer prices or hours waited for its unsaved text | They stayed hidden, also in PDF and Copy, until some later change. |
| 7 | Newer official data could not be read once | It was not tried again until some later change (in the ordinary reload, and after an Early Ride Time save in the first version of this correction). |
| 8 | Personal Sync imported another computer's Passdown for the open date, newer official data reloaded before the sync pass announced it, and something was typed | The fields still showed the old values but counted as based on the imported version. The next save overwrote the other computer's values, and no conflict was recorded. |

All are in the published RC.16 (`50b908d`): `AssociateViewModel.cs` and
`EarlyRideTimeEditorViewModel.cs` are identical there and in `main` at the baseline.

## Cause

One cause: an operation that waits (network, Early Ride Time save, date load) put a complete Passdown on screen when it
finished, without asking whether that date was still selected or whether something had been typed since. The automatic
online check and the Personal Sync reload already asked; Check Online, the Early Ride Time save and the date load did not
ask all of it. Two neighbouring gaps with the same cause are closed with it, because the authorized behaviour ("saved to
the correct date", "rapid date changes") needs them: text typed while the next date loads, and a slower date change
finishing after a newer one.

The Early Ride Time panel had the same weakness: it did not know its own date. Its actions used whatever date was selected at
that moment.

## Correction

Described in [desktop-ui.md](architecture/desktop-ui.md). Source: `AssociateViewModel.cs`, `EarlyRideTimeEditorViewModel.cs` and two
label bindings in `AssociateView.axaml`. No change to storage, schema, sync formats, retrieval, PDF content, finalized records,
dependencies or configuration.

- **The panel belongs to one date** (`TargetDate`). Save and Remove write that date or its month, its labels name it, and it closes with
  it, also when the next date cannot be loaded. This is the rule the Phase 36C record already states ("a save writes the month
  or date whose values the panel was showing"), so no product decision was needed. Personal Sync's conditional saves are unchanged.
- **One way to show what waited.** An Early Ride Time save replaces only that value. Official data that waited for the panel then
  takes the ordinary clean-editor reload, after a save as after Close. It keeps waiting while anything is unsaved, and
  after a failed read.
- **Every reload of a clean editor** (official data, Personal Sync) reads again when something was typed and saved during its read.
- Saving one section of the panel no longer marks unsaved text in the other section, or typed during the save, as saved.

- **A stored Passdown that changed is always shown in full.** The reload that leaves the rows alone when only verification times changed
  now applies only if the stored Passdown is still the version the fields came from. Conflict detection and resolution are unchanged.

Four related gaps with the same cause, found by the second review and needed for the behaviour above:

| Gap | Now | Behaviour change | Test |
|---|---|---|---|
| A check worked, but reading its result back failed | Read again at once, or after the next save | Newer prices appear instead of staying hidden | `WhenOnlyShowingACheckResultFails…` |
| A panel opened for a date whose selection was then refused stayed open | It closes with that date | After a refused change, no panel stays open for the refused date | `ARefusedDateChange_ClosesAPanel…` |
| Official data stored after a date load had read, before it was shown | The load reads again | One extra local read | `OfficialOrEarlyRideTimeData_StoredAfterARunningRead…` |
| Applying new Passdown defaults could bring back an older Early Ride Time | It reads again too | None visible | same |

Behaviour an associate can notice:

- After Check Online with a date change, no result or failure message appears for the date now on screen (it was not the date checked).
- Closing the Early Ride Time panel can show newer prices and hours at once.
- An open Early Ride Time panel stays open when Check Online finishes; before, it closed and its unsaved text was lost.
- An unfinished number or time stays in its field with its message when the same date reloads.

Not changed: the price pop-up still closes without saving when the product list reloads (approved Phase 35C behaviour).

## Known limits, found in review and not changed

Unless noted, they existed before; they are outside the authorized defects:

- **Operational notes** were a separate finding here. They are corrected after RC.17: defect 9, below.
- If a refused date change is followed by a failing read of an older one, the restored date shows a load error with empty
  fields. Its text is already saved.
- Unsaved Early Ride Time text is discarded by a date change, as always (Phase 36C); it is never autosaved. Since the correction of 2026-12-26 text whose save failed holds the date.
- An Early Ride Time save that fails after the date was changed shows no message, because its panel is closed.
- If a month is saved while the panel is being opened on another day of that month, the next save of the month can ask to resolve a
  conflict that is none. New with this correction: before, the later save would have replaced the month without asking. *Corrected statement (2026-12-26):* this
  record said "Nothing is lost". That was wrong: if another computer's version of that month was waiting for a decision, the false conflict replaced it. Corrected in
  [personal-sync-conflict-preservation.md](personal-sync-conflict-preservation.md).
- Changing dates back and forth quickly with unsaved Early Ride Time text, while official data changes, can leave older prices until the next change.
- A Personal Sync import that arrives while its date is still loading can stay hidden, also in PDF and Copy, until the next reload. An edit then becomes an
  ordinary conflict, so nothing is overwritten silently.
- Create PDF does nothing, without a message, when the date changes in the moment it is pressed.
- Morning Message does not yet check, as Copy now does, that the Passdown it takes in is the date on screen.
- Text typed after a date failed to load belongs to no date and is not saved; the error message is on screen then.

## Tests

`PassdownTextLossTests`, and on the real services with a SQLite file that is read back by a second "start"
`PassdownTextLossPersistenceTests` and `EarlyRideTimeDateOwnershipTests`. Defect 8 is in `OpenEditorSyncProtectionTests`. Reads, saves and checks are held by gates; nothing waits on a clock.
With three cases in the existing Early Ride Time test classes these are 49 cases. Three runs each: 44 or 45 fail on unmodified `main`; the
same 18 fail every time on the first version of this correction (`47271ed`); all pass now. Four more cases came from the second review (a
panel opened for a refused date, a check result that could not be shown, newer data stored during a running read); they fail on `47271ed` too.

- **Personal Sync (defect 8):** two computers, each with its own database, run real sync passes over one temporary folder; the official reload happens between
  import and announcement. It fails on `main` and on `47271ed`: the imported value is neither on screen nor stored after the next edit. A second case checks that
  unsaved text still becomes an ordinary conflict; a third imitates only the database write. Limits: the announcement is handed to the editor by the test, no
  real OneDrive takes part, and how often the moment occurs in use is not known.
- `ADateChangeOvertakenByANewerOne…` depends on unmodified `main` on the order in which two waiting continuations run, so it fails there
  usually, not always. `ADateChangeOvertakenJustBeforeItsLoad…` forces the one order that showed the older date. The
  first stays, because its other orders save one date's fields to another date.
- `TextTypedWhileADateFailsToLoad…` fails on `main` only because the text was stored 0.8 s later instead of at once.
- Some cases pass on older source and guard behaviour that must not change.
- **Changed expectation:** `Phase36CErtEditorIntegrationTests.ADirtyEditor_DefersAnOfficialDataReload…` pressed Close, reported a second change, and
  expected one read in all. It thereby accepted defect 6: that Close itself showed nothing. Waiting protects unsaved text only, and Close
  discards that text; the specification asks for current official data in the workspace, PDF and Copy. It now requires that Close reads
  exactly once and shows the newer hours, that a further change is read too, and that Close without waiting data reads nothing.
- They run through `UiThreadPump`: a test that waits for a gate can otherwise hang when it is the first in its process.

Product specification: reviewed, no change required (§22 already requires that autosave preserves manual information and that
stale results do not replace the current date). Architecture documentation: updated.

## Windows check

The owner tested an unsigned local package built from `a4e24b5` on Windows and reported on 2026-12-25: "all is fine". This is an overall
result without notes per check. Real OneDrive was not part of it, and moments that need special timing rest on the automated Mac tests.
The checklist covered, among others:

1. Check Online, press Next Day at once, wait: the fields belong to the new date. Type a number, restart: it is on the new date only.
2. Check Online and type in Pre-solds and a time field while it runs: both stay, and are there after a restart.
3. Type in Pre-solds and press Save in Early Ride Time at once: the number stays, and is there after a restart.
4. After step 1, Create PDF and Copy show the new date's values.
5. Early Ride Time: Save Override, Save Monthly and Remove Override each change only the date or month the panel names, also after a restart.

## Defect 9: operational notes (after RC.17)

Authorized by the product owner on 2026-12-25. Branch `fix/operational-note-text-loss`, from `main` at `b1e9415`. Merged into `main` on 2026-12-25
(PR #26, `be150e4`), **released in RC.18.** Windows: the owner reported "all fine" on 2026-12-25 for the five everyday checks as a whole, with a local package built from `c6dc4ff`; rare failure paths are covered by automated tests only. RC.17 and every earlier version with included notes have the defect; the RC.17 release notes name it as a known issue.

| What the associate did | What happened |
|---|---|
| Typed while a note was being added, removed or updated in the Passdown | The text left the screen and was not stored. If autosave ran in that moment, the note change was put back in the stored Passdown |
| The same, then selected another date | The text was stored, but the note change was undone |
| Pressed Add while the next date was still loading | The note went to the next date |
| Changed a note, and a step after storing it failed | The next edit undid the note change and recorded a sync conflict that is none |
| Changed a note while the Early Ride Time panel was open | The panel closed |

**Cause.** The same as before: a complete, older Passdown was put on screen when the note was stored. In addition, the note change and autosave both
write the stored Passdown, and nothing kept them apart. Reading again after the note change, as the earlier corrections do, is therefore not enough: saving the typed
text first would remove the note again and report a sync conflict that is none.

**Correction** (`AssociateViewModel.cs` only). The three note actions share one path: it belongs to the date whose Passdown is on screen, autosave waits until
the note is stored, and then only the notes are replaced on screen. Text typed meanwhile is saved afterwards, together with the notes. If Personal Sync had
imported another version meanwhile, it is shown. When there is unsaved text it becomes an ordinary conflict instead, also when it differs only in its notes, and only the associate's own
note change is made on screen, so each side of the conflict keeps its own notes. After a failed note change the stored Passdown is read and treated the same way. No change to storage, sync formats, PDF content or
finalized records.

**Tests.** `OperationalNoteTextLossTests`: 29 cases over the real services and a SQLite file; the note change is held by a gate, nothing waits on a clock. 22 fail without the
correction; the others guard behaviour that must not change. Their test data is text, not an enum of the test project: listing such an enum loads the project on the wrong
thread, and every real-window class fails (seen in the first full run).

**Known limits,** found in the independent review and not changed: three failure paths, assessed below; changing the Passdown defaults for a date that was never
saved, with unsaved Early Ride Time text, and then typing during its first note can record a conflict that is none (nothing is lost); closing the app does not wait for a note
change when nothing else is unsaved, as before; after a refused date change an added note can still be offered once more, which is harmless.

Product specification: reviewed, no change required (§13.2, §22). Architecture documentation: updated ([desktop-ui.md](architecture/desktop-ui.md)).

### Failure paths of defect 9, assessed 2026-12-25 (corrected as defect 10, below)

The same 17 probe cases ran twice on unmodified `main` (`b1e9415`) and on `2ccef5c`: real services, synthetic records, a temporary SQLite file, and real database
faults (a trigger that refuses the write, a table that cannot be read).

| | `main` | `2ccef5c` | Persisted result |
|---|---|---|---|
| **A.** The note change cannot be stored | No message; the status stays "Saved" | The same | Nothing is lost. The note list and its check boxes show the true state |
| **B.** The note change is stored, then a later step fails | The screen shows the old notes; the next edit undoes the change and records a conflict that is none | Corrected when the Passdown can be read again at once; otherwise the same as `main` | See below |
| **C.** Personal Sync imported another wording of an included note, Remove or Update of that note cannot be stored, and the associate types meanwhile | This Passdown keeps its wording; the import is in the conflict | **Regression:** the import's wording replaces this one's, and both sides of the conflict hold it | The older wording is nowhere in the database any more. The note stays included; its source note and all other text are kept |

**B in detail.** The conflict holds the version with the note change but without the later text, the Passdown holds the opposite; choosing one side drops the other. Without a
later edit nothing is lost: reopening the date shows the note. There is one conflict per date, and an editor save replaces it. A second such failure therefore
drops the first preserved version, and **a real conflict that was waiting is replaced by the false one: the other computer's version is then nowhere in this
database.** Whether its sync folder still holds it was not examined.

## Defect 10: note changes that fail

Approved by the product owner on 2026-12-25 (corrections A, B and C of the assessment above); same branch, on top of `8874059`. Merged with defect 9 on 2026-12-25 (PR #26, `be150e4`), **released in RC.18;** Windows as stated there.

**Correction.**

- **A.** A note change that was not stored is said in its own red line of the message area. A successful save of something else does not clear it; the next note change or another date does.
  A later success of the same note withdraws it; after a success of another note it says that an earlier change failed.
  If the result cannot be read, the line says that it is not certain. If the failure arrives when another date is open, it names its date.
- **B.** After a failure only the stored Passdown is read, without prices or hours (`ReadStoredDraftAsync`). A stored change is taken over, so the next save neither undoes it nor
  records a conflict, and a waiting conflict stays as it is. While even that cannot be read, nothing is written for that date: the save fails visibly, the text stays, and every later
  edit, Retry Save or note change tries again. Without unsaved text nothing is blocked, and another date can be opened.
- **C.** If the change was not stored, this Passdown keeps its wording of the note, and the import becomes the other side of the conflict. An Update is recognized
  by the time its copy was made, because the stored wording can be an imported one. Without unsaved text an import is shown in full, as always.

No change to the database schema, storage or sync formats, conflict rules, PDF content or finalized records.

**Tests.** `OperationalNoteFailurePathTests`: 63 cases with real faults of a SQLite file; stored Passdowns and conflicts are read from the file, also after a restart. With the message
checks taken out, 39 of the first 55 fail on `main` and 38 on `2ccef5c`; C fails only there. Four window cases check the message at 1536 × 960 and at the minimum size of 960 × 640, in Light and Dark, with the preview shown and hidden.
The 17 probe cases of the assessment give the right result in every case.

**Known limits.** An Update is judged by this computer's clock: if the clock is set back during the failing change, a stored Update can be taken for one that was not stored. After an
Update settled this way, a still newer source note is offered again only after the date is reopened.

### Separate: one conflict per date (Personal Sync)

> **Corrected on `main` 2026-12-26 (pull request #28), released in RC.18:** [personal-sync-conflict-preservation.md](personal-sync-conflict-preservation.md). The text below describes RC.17 and `main` at `a03a96f`.

Found during this work, on `main` as well, **not corrected**; probes with synthetic records on one computer:

- **Confirmed:** a date holds one preserved version. When the stored Passdown changes underneath an open editor twice, with an edit after each, the second version replaces the first, which
  is then nowhere in this database.
- **Confirmed:** an ordinary save, without any note, that is stored but whose sync state cannot be written counts as failed. The next edit then records a conflict that is none, and it replaces
  a waiting genuine one in the same way.
- **Not tested:** whether the sync folder, the other computer or an earlier OneDrive version still has the replaced version, and how often a real sync pass can cause the first case (an import
  pauses while a date is in conflict; the probe wrote the stored Passdown directly).
