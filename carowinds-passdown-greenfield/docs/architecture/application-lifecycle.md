# Application lifecycle

Current-state guide — see [review baseline](../architecture.md).

Desktop `App.axaml.cs` is the composition root. Apply saved appearance before the window, check migrations before using storage, initialize services and show the main window. Start sync, refresh, backfill, update checking and (Phase 37C) the weather monitor after window setup; the weather monitor stops with the official-data refresh in the bounded shutdown; PDF engine warm-up is posted after window open. Keep required shutdown/update flushes and cancellation. Eager workspace construction preserves navigation state; measure Windows startup before deferring loads. The scheduled-refresh entry point shares service composition; consult actual `Program.cs` and current registrations before changing startup.

**Ending the app (correction of 2026-12-26).** Closing the window flushes edits; if text could not be saved, `MainViewModel.HoldCloseForUnsavedText` keeps the window open once per text. Closing and installing an update both use `App.StopPersonalSyncAsync`: the running pass is cancelled between two records, waiting ends after 2 s, and no last pass is sent. An update then flushes once more. **Since 2026-12-29 (unreleased):** `FlushPendingEditsAsync` covers every editor and `UnsavedPlaces` names what is left; if that last flush fails, the app stays open, `IPersonalSyncCoordinator.Start` resumes Personal Sync and the History folder check, and `CloseForUpdateAsync` reports false. While Restart and Install runs, `MainViewModel.IsInteractionEnabled` disables the window's content. See [updater-unsaved-text-protection.md](../updater-unsaved-text-protection.md) and [personal-sync-conflict-preservation.md](../personal-sync-conflict-preservation.md).

## Evidence and detailed implementation records

- [phase34a-repository-performance-audit.md](../phase34a-repository-performance-audit.md)
- [phase34b2-general-performance-optimization.md](../phase34b2-general-performance-optimization.md)
- [phase23a-save-failure-freeze-fix.md](../phase23a-save-failure-freeze-fix.md)
- [phase23d-github-updater.md](../phase23d-github-updater.md)
