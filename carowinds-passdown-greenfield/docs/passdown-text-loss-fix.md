# Passdown text loss and wrong-date correction

Authorized by the product owner on 2026-12-25 as a limited exception to the SLOP AUDIT investigation. Prepared locally;
not pushed, merged, versioned or released. Reviewed source baseline: `4e35c84` (`main`). Not validated on Windows.

## Defects

| | What the associate did | What happened |
|---|---|---|
| 1 | Check Online, then another date before it finished | The header showed the new date, the fields the old one. Typing was saved to the old date; Create PDF and Copy used the old date. An edit already waiting on the new date was saved together with the old date's values. |
| 2 | Typed while Check Online ran | The text disappeared when the check finished, unless autosave had just stored it. |
| 3 | Saved or removed Early Ride Time within 0.8 s of typing, or after "Save failed" | The unsaved text disappeared. |

All three are in the published RC.16 (`50b908d`), `main`, and both Placement branches: the file is identical in RC.16 and
`main`, and the Placement branches differ from it by a few unrelated lines.

## Cause

One cause: an operation that waits (network, Early Ride Time save, date load) put a complete Passdown on screen when it
finished, without asking whether that date was still selected or whether something had been typed since. The automatic
online check and the Personal Sync reload already asked; Check Online, the Early Ride Time save and the date load did not
ask all of it. Two neighbouring gaps with the same cause are closed with it, because the authorized behaviour ("saved to
the correct date", "rapid date changes") needs them: text typed while the next date loads, and a slower date change
finishing after a newer one.

## Correction

Described in [desktop-ui.md](architecture/desktop-ui.md). Source: `AssociateViewModel.cs`; in
`EarlyRideTimeEditorViewModel.cs` only comments changed. No change to storage, schema, sync formats, retrieval, PDF content,
finalized records, dependencies or configuration.

Behaviour an associate can notice:

- After Check Online with a date change, no result message appears for the date now on screen (it was not the date checked).
- An open Early Ride Time panel stays open when Check Online finishes; before, it closed and its unsaved text was lost.
- An unfinished number or time stays in its field with its message when the same date reloads.

Not changed: the price pop-up still closes without saving when the product list reloads (approved Phase 35C behaviour).
Adding, removing or replacing an operational note saves first and checks the date, but text typed during that very short
local save is not separately protected.

## Tests

`PassdownTextLossTests` (23 cases, controlled gates, no real waiting) and `PassdownTextLossPersistenceTests` (3 cases, real
service and SQLite file, read back by a second "start" of the editor). On the unmodified source 23 or 24 of the 26 fail: the
date change overtaken by a newer one depends there on which of the two finishes last. `TextTypedWhileADateFailsToLoad…`
fails only because the text was stored 0.8 s later instead of at once. The other two already passed and guard existing
behaviour (a check that throws, a date change during an Early Ride Time save). All 26 pass with the correction, together
and each one alone; they run through `UiThreadPump`, because a test that waits for a gate can otherwise hang when it is the
first in its process.

Product specification: reviewed, no change required (§22 already requires that autosave preserves manual information and that
stale results do not replace the current date). Architecture documentation: updated.

## Windows check still owed

1. Check Online, press Next Day at once, wait: the fields belong to the new date. Type a number, restart: it is on the new date only.
2. Check Online and type in Pre-solds and a time field while it runs: both stay, and are there after a restart.
3. Type in Pre-solds and press Save in Early Ride Time at once: the number stays, and is there after a restart.
4. After step 1, Create PDF and Copy show the new date's values.
