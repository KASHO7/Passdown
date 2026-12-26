# Personal Sync

Current-state guide — see [review baseline](../architecture.md).

File-based exchange is distinct from the live SQLite database. Preserve existing formats, atomic writes, identities, revision/conflict handling and immutable finalized records. Synced official price observations are distinct from overrides; preserve ERT conflict resolution. Morning Message sync is retired and its old files remain untouched; the Phase 39 Morning Message is local-only (`morning-message-v2.json`) and adds no sync channel, folder or setting. Phase 40 Admissions Placement (`admissions-placement.json`) is local-only as well and adds no sync channel, folder or setting. Device-local appearance, motion, navigation and preview preferences are not synchronized. Phase 34B-2 deferred transient sharing-violation retries; existing full-disk HResult checks are not sharing-violation retries.

**Mutable records (correction of 2026-12-26; tested automatically on a Mac only, unreleased).** Drafts, notes and ERT records are one shared file per record.

- *Received versions (Phase 43S2/43S3).* `SyncEnvelope.Includes` (optional; envelope version 1, schema 18) lists, per computer id, the revision a version was made from. `SyncReconciliation` lets a file or deletion replace unchanged local content only when it includes the version held here (`SyncVersions`) and no conflict is open. `SyncedRevision` is the number this computer published the held version under, 0 when it was received. `SyncRecordPublisher` is the one way a record gets into the folder: it reads the file it would replace and holds the change back if that file is unread, damaged or from a newer version (`HeldBackFiles`).
- *One transaction.* Every service that stores such a record calls `ISyncChangeTracker.MarkLocalChangeAsync` with its unit of work, after the data and the conflict recorder and before the commit. `RequestSync` and change notices follow the commit.
- *One waiting version.* `sync_conflicts` holds one version per record. `OpenEditorConflictRecorder` throws `UndecidedConflictException` when a different version waits, which rolls the save back; the same content needs no second place. While the state is `Conflicting`, passes neither import nor export the record.
- *Repair before importing.* `PersonalSyncService.RepairConflictStatesAsync` gives a waiting version without its state the state back, and clears a state without its version so that the record is compared with the folder again. A folder change keeps waiting versions without their numbers, which mean nothing in the new folder.
- *Decisions.* `PublishDecisionAsync` writes the decision, then the file, then commits. If the app ends between file and commit, the conflict is still open. Whichever version is then chosen goes out, because `AfterKnownFileAsync` finds this computer's own file with other content than it holds. The same check settles agreements RC.17 recorded wrongly.

`PersonalSyncCoordinator.StopAsync` ends every kind of pass and waits at most 2 s. Record: [personal-sync-conflict-preservation.md](../personal-sync-conflict-preservation.md).

## Evidence and detailed implementation records

- [personal-sync-architecture.md](../personal-sync-architecture.md)
- [phase31b-product-details-price-history-ert-sync.md](../phase31b-product-details-price-history-ert-sync.md)
- [morning-message-rollback.md](../morning-message-rollback.md)
- [phase34b2-general-performance-optimization.md](../phase34b2-general-performance-optimization.md)
