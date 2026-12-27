using System.Security.Cryptography;
using System.Text.Json;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;
using Microsoft.Data.Sqlite;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>
/// <see cref="IPersonalSyncService"/> — the one Phase 16C/16D/16E sync pass: import every valid
/// Associate draft/Operational Note file (including tombstones, Phase 16D §11-§18) and every valid
/// finalized History/PDF pair (Phase 16E §11-§19), detect (never auto-resolve) conflicts — persisting
/// the full conflicting remote envelope so resolution UI can act on it after a restart (§2) — then
/// export local pending/bootstrap changes, including any pending local deletion (§13) and any
/// never-synced finalized passdown (§10/§22). Reuses <see cref="IPersonalSyncSettingsService"/> for
/// readiness/folder/manifest checks rather than re-implementing that logic (spec §1 "identical to Phase
/// 15/16B" when sync is off or not ready). Draft/note conflict/idempotence/deletion decisions are
/// delegated to <see cref="SyncReconciliation.Decide"/>; finalized-passdown decisions to the simpler,
/// insert-only <see cref="FinalizedPassdownSyncReconciliation.Decide"/> (Phase 16E §12 — a different
/// conflict model, not reused verbatim from drafts/notes). This type only does filesystem
/// enumeration/I-O and repository calls around those pure decisions. A failure isolated to one History
/// record (malformed JSON, missing/corrupt PDF, an integrity conflict) never blocks drafts/notes sync,
/// and vice versa (Phase 16E §23).
/// </summary>
public sealed class PersonalSyncService(
    IPersonalSyncSettingsService settingsService,
    ISyncConfigurationStore configurationStore,
    IDeviceIdProvider deviceIdProvider,
    IAssociateDraftRepository draftRepository,
    IOperationalNoteRepository noteRepository,
    IFinalizedPassdownRepository finalizedPassdownRepository,
    ISyncEntityStateRepository stateRepository,
    ISyncConflictRepository conflictRepository,
    IClock clock,
    IMonthlyErtRepository monthlyErtRepository,
    IErtDateOverrideRepository ertDateOverrideRepository,
    IUnitOfWorkFactory? unitOfWorkFactory = null,
    ISyncLocalChangeNotifier? changeNotifier = null,
    IOfficialPriceHistorySync? officialPriceHistorySync = null,
    SyncTransferGate? transferGate = null,
    IFinalizedPassdownVersionRepository? finalizedVersionRepository = null,
    HistoryFolderCheckStore? folderCheckStore = null) : IPersonalSyncService
{
    /// <summary>A version and the conflict that goes with it are stored together or not at all.</summary>
    private readonly IUnitOfWorkFactory? _versionUnitOfWork = finalizedVersionRepository is null || unitOfWorkFactory is not null
        ? unitOfWorkFactory
        : throw new ArgumentNullException(nameof(unitOfWorkFactory), "Keeping finalized versions needs transactions.");

    private readonly SyncTransferGate _gateToFolder = transferGate ?? new SyncTransferGate(configurationStore);

    private static readonly JsonSerializerOptions DraftPayloadWriteOptions = new();

    /// <summary>
    /// Prevents two sync passes from running concurrently in this process (spec §27) — a plain local
    /// primitive, deliberately not <c>IScheduledRefreshLock</c> (that lock exists to serialize
    /// scheduled *retrieval* refreshes on one machine; cross-device simultaneity here is expected and
    /// handled by revision/conflict logic, not a shared lock).
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Phase 18B PERF-001: (length, last-write) of each remote history PDF this process has fully
    /// byte-validated, keyed by path. Only ever used to force a re-validation when a file changed
    /// during this session — never as proof of identity on its own (see <see cref="CanSkipPdfRevalidation"/>).
    /// </summary>
    private readonly Dictionary<string, (long Length, DateTime LastWriteUtc)> _validatedHistoryPdfs = new(StringComparer.Ordinal);

    /// <summary>Phase 18B PERF-001 instrumentation (tests/measurement only): remote history-PDF bytes read during the last completed pass.</summary>
    internal long LastPassHistoryPdfBytesRead { get; private set; }

    /// <summary>Phase 18B PERF-001 instrumentation: remote history PDFs whose byte re-validation was skipped during the last completed pass.</summary>
    internal int LastPassHistoryPdfRevalidationsSkipped { get; private set; }

    public async Task<PersonalSyncResult> RunAsync(CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return PersonalSyncResult.AlreadyRunning();
        }

        // Phase 16F §26: the in-process gate above only protects this one process — a second app
        // instance on the same device has its own gate. This adds the minimum cross-process guard.
        using var processLock = PersonalSyncProcessLock.TryAcquire();
        if (processLock is null)
        {
            _gate.Release();
            return PersonalSyncResult.AlreadyRunning();
        }

        try
        {
            while (true)
            {
                try
                {
                    return await RunPassAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (SyncSettingsChangedException)
                {
                    // The user's latest choice counts: nothing more goes to or comes from the earlier folder. Start again with what is stored now.
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<PersonalSyncResult> RunPassAsync(CancellationToken cancellationToken)
    {
        Counters? counters = null;
        try
        {
            var snapshot = await settingsService.LoadForSyncAsync(cancellationToken).ConfigureAwait(false); // takes its own turn

            if (!snapshot.PersonalSyncEnabled)
            {
                return PersonalSyncResult.Disabled();
            }

            if (snapshot.Status != PersonalSyncStatus.Ready)
            {
                return PersonalSyncResult.NotReady(snapshot.Status, snapshot.StatusDetail);
            }

            var root = snapshot.SyncRootPath!;
            var deviceId = deviceIdProvider.GetOrCreateDeviceId();
            var now = clock.UtcNow;
            counters = new Counters();

            // Phase 18B REL-007: best-effort, never throws; only this app's own stale temp names.
            using (await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false))
            {
                SyncTempFileCleaner.CleanStaleTempFiles(root);
                await HistoryRecovery.NoteLossAsync(configurationStore, stateRepository, now, isSync: true, cancellationToken).ConfigureAwait(false); // before anything is taken back or cleared
                counters.OwnFilesMayBeDeleted = await ReconcileSyncSpaceAsync(snapshot.SyncSpaceId, root, deviceId, cancellationToken).ConfigureAwait(false);
                await RepairConflictStatesAsync(now, cancellationToken).ConfigureAwait(false);
            }

            await ImportDraftsAsync(root, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
            await ImportNotesAsync(root, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
            await ImportHistoryAsync(root, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
            await ImportMonthlyErtsAsync(root, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
            await ImportErtDateOverridesAsync(root, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
            await ExportDraftsAsync(root, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
            await ExportNotesAsync(root, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
            await ExportHistoryAsync(root, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
            await ExportMonthlyErtsAsync(root, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
            await ExportErtDateOverridesAsync(root, deviceId, now, counters, cancellationToken).ConfigureAwait(false);

            // Phase 26: verified official price history — its own merge-only channel, after every
            // existing entity so a price-history problem can never block drafts, notes or History.
            await SyncOfficialPriceHistoryAsync(root, deviceId, now, counters, cancellationToken).ConfigureAwait(false);

            using (await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false))
            {
                // A change during the last record: this result would describe the wrong folder.
                await NoteRecoveredAsync(root, snapshot.SyncSpaceId, counters, cancellationToken).ConfigureAwait(false);
            }

            LastPassHistoryPdfBytesRead = counters.HistoryPdfBytesRead;
            LastPassHistoryPdfRevalidationsSkipped = counters.HistoryPdfRevalidationsSkipped;
            return counters.ToResult();
        }
        finally
        {
            // Published even when the pass ended early with an exception: every change listed here
            // was already committed, and a clean open editor showing it must still reload.
            if (counters is { ChangedLocally.Count: > 0 })
            {
                changeNotifier?.Publish(counters.ChangedLocally.Distinct().ToList());
            }
        }
    }

    /// <summary>
    /// Phase 16F §19/§20: audits whether the configured folder's manifest still identifies the same
    /// sync universe this device last reconciled against. <see cref="SyncEntityState.SyncedContentHash"/>
    /// only ever means "this device confirmed its content matches what's in the sync folder" — it says
    /// nothing about *which* folder that was. Without this check, switching to a different (possibly
    /// empty) folder would make every already-"synced" record silently skip export forever, because its
    /// stale hash still matches — the exact release-critical bug this phase's design doc calls out.
    /// A first-ever sync (no <see cref="SyncConfiguration.LastKnownSyncSpaceId"/> yet) simply adopts the
    /// current folder's identity with no reset (nothing has been synced to anything yet). A genuine
    /// mismatch wipes every entity's sync bookkeeping (Phase 16D's tombstone/conflict state included, but not this computer's own count) so
    /// every record above is re-evaluated fresh against the new folder's actual contents through the
    /// normal reconciliation rules — never a blind re-export, since the new folder may already hold
    /// equivalent content from another device that used it first. A missing, damaged or unexpected identity in the
    /// folder this computer already knows never gets here: <see cref="PersonalSyncSettingsService"/> pauses the sync before.
    /// </summary>
    private async Task<bool> ReconcileSyncSpaceAsync(Guid? currentSyncSpaceId, string root, Guid deviceId, CancellationToken cancellationToken)
    {
        if (currentSyncSpaceId is not { } spaceId || spaceId == Guid.Empty)
        {
            return true; // No identity, nothing safe to compare.
        }

        var configuration = await configurationStore.LoadAsync(cancellationToken).ConfigureAwait(false);

        if (configuration.LastKnownSyncSpaceId == spaceId && configuration.LastKnownSyncRootPath == root)
        {
            return configuration.OwnFilesMayBeDeleted; // Same sync universe as last time — nothing to reconcile.
        }

        if (configuration.LastKnownSyncSpaceId is { } last && last != spaceId)
        {
            // A real mismatch, not just "never synced before" — rebase local sync metadata so nothing
            // from the old folder is mistaken for already being shared with the new one. A version still waiting for a decision may exist
            // nowhere else and stays, a finalized one too (with its PDF in finalized_passdown_versions). Its number doesn't: the computers count from the start again in the new folder.
            // The settings first: an interruption must neither look like a lost database (HistoryRecovery) nor let deleted records return.
            var hadStates = await HasStatesAsync(cancellationToken).ConfigureAwait(false);
            await configurationStore.UpdateAsync(
                current => current with { NewestHistoryStateUtc = DateTimeOffset.MinValue, OwnFilesMayBeDeleted = current.OwnFilesMayBeDeleted || hadStates }, cancellationToken).ConfigureAwait(false);
            await using var unitOfWork = unitOfWorkFactory is null ? null : await unitOfWorkFactory.BeginAsync(cancellationToken).ConfigureAwait(false);
            foreach (var waiting in await conflictRepository.ListAsync(cancellationToken).ConfigureAwait(false))
            {
                await conflictRepository.UpsertAsync(
                    waiting with { RemoteDeviceId = Guid.Empty, RemoteRevision = 0, NewerRemoteDeviceId = null, NewerRemoteRevision = null, NewerRemoteDetectedAtUtc = null },
                    unitOfWork, cancellationToken).ConfigureAwait(false);
            }

            // This computer's own count goes on for everything it still has: back in a folder it has used before, a number starting from the
            // beginning would be one the other computers have already seen, and they would ignore the edit as old.
            var held = await ListHeldStatesAsync(cancellationToken).ConfigureAwait(false);
            await stateRepository.ClearAllAsync(unitOfWork, cancellationToken).ConfigureAwait(false);
            foreach (var state in held)
            {
                // The numbers sent so far are noted too: in a folder used before, this computer's own file with one of them is known.
                var sent = state.SyncedRevision > 0 ? state.SyncedRevision : state.LastRemoteDeviceId is null ? (int?)null : state.LocalRevision;
                await stateRepository.UpsertAsync(
                    SyncEntityState.CreateNew(state.EntityType, state.EntityId, state.UpdatedAtUtc) with
                    {
                        LocalRevision = Math.Max(state.LocalRevision, state.SyncedRevision) + 1,
                        LastRemoteDeviceId = sent is null ? null : deviceId,
                        LastRemoteRevision = sent,
                    },
                    unitOfWork, cancellationToken).ConfigureAwait(false);
            }

            if (unitOfWork is not null)
            {
                await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        // Only these fields, whatever the user has chosen since: they say which folder the records above were numbered for.
        return (await configurationStore.UpdateAsync(current => current with { LastKnownSyncSpaceId = spaceId, LastKnownSyncRootPath = root }, cancellationToken).ConfigureAwait(false)).OwnFilesMayBeDeleted;
    }

    /// <summary>
    /// The files this pass saw are taken back, except those listed here by their date. Without a history folder nothing was seen: while records are
    /// known to have been sent, it may not have arrived yet, and the dates go on waiting.
    /// </summary>
    private async Task NoteRecoveredAsync(string root, Guid? syncSpaceId, Counters counters, CancellationToken cancellationToken)
    {
        var configuration = await configurationStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!configuration.PersonalSyncEnabled) // can't be read just now
        {
            return;
        }

        if (configuration is { RecoverUntilUtc: not null } && counters.HistoryFileNames is null && configuration.NewestHistoryStateUtc > DateTimeOffset.MinValue)
        {
            return;
        }

        var notHere = new HashSet<DateOnly>();
        if (configuration is { RecoverUntilUtc: not null } or { RecoverDates: not null })
        {
            var known = folderCheckStore?.Load(out _) is { } memory && memory.FolderPath == root && memory.SyncSpaceId == syncSpaceId
                ? memory.Files.Where(file => file.Value.WasHere).Select(file => file.Key) : [];
            foreach (var name in (counters.HistoryFileNames ?? []).Concat(known))
            {
                if (SyncPathService.TryParseHistoryFileName(Path.GetFileNameWithoutExtension(name), out var date, out _))
                {
                    notHere.Add(date);
                }
            }

            notHere.ExceptWith((await finalizedPassdownRepository.ListForSyncAsync(cancellationToken).ConfigureAwait(false)).Select(record => record.PassdownDate));
        }

        var newest = await HistoryRecovery.NewestStateAsync(stateRepository, cancellationToken).ConfigureAwait(false);
        if (configuration is { RecoverUntilUtc: not null } or { RecoverDates: not null } || configuration.NewestHistoryStateUtc != newest)
        {
            try
            {
                await configurationStore.UpdateAsync(current => HistoryRecovery.AfterSync(current, notHere, newest), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The sync itself is complete. What was noted before stays: the dates wait on, and the next sync notes this again.
            }
        }
    }

    private async Task<bool> HasStatesAsync(CancellationToken cancellationToken)
    {
        foreach (var entityType in Enum.GetValues<SyncEntityType>())
        {
            if ((await stateRepository.ListByTypeAsync(entityType, cancellationToken).ConfigureAwait(false)).Count > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The drafts, notes and Early Ride Time records that exist here. A deleted one isn't among them: its deletion is not announced to another folder.</summary>
    private async Task<List<SyncEntityState>> ListHeldStatesAsync(CancellationToken cancellationToken)
    {
        var held = new List<SyncEntityState>();
        foreach (var entityType in new[] { SyncEntityType.AssociateDraft, SyncEntityType.OperationalNote, SyncEntityType.MonthlyErt, SyncEntityType.ErtDateOverride })
        {
            foreach (var state in await stateRepository.ListByTypeAsync(entityType, cancellationToken).ConfigureAwait(false))
            {
                var exists = entityType switch
                {
                    SyncEntityType.AssociateDraft => SyncEntityIdentity.TryParseDraftId(state.EntityId, out var date)
                        && await draftRepository.GetAsync(date, cancellationToken).ConfigureAwait(false) is not null,
                    SyncEntityType.OperationalNote => SyncEntityIdentity.TryParseNoteId(state.EntityId, out var noteId)
                        && await noteRepository.GetByIdAsync(noteId, cancellationToken).ConfigureAwait(false) is not null,
                    SyncEntityType.MonthlyErt => SyncEntityIdentity.TryParseMonthlyErtId(state.EntityId, out var year, out var month)
                        && await monthlyErtRepository.GetAsync(year, month, cancellationToken).ConfigureAwait(false) is not null,
                    _ => SyncEntityIdentity.TryParseErtDateOverrideId(state.EntityId, out var day)
                        && await ertDateOverrideRepository.GetAsync(day, cancellationToken).ConfigureAwait(false) is not null,
                };
                if (exists)
                {
                    held.Add(state);
                }
            }
        }

        return held;
    }

    /// <summary>
    /// Before anything is imported: a waiting version and the state that protects it belong together, but RC.17 and earlier could leave one
    /// without the other. A version without its state gets it back. A state without its version would hold the record back for ever, so the
    /// record is compared with the folder again as if for the first time.
    /// </summary>
    private async Task RepairConflictStatesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var unitOfWork = unitOfWorkFactory is null ? null : await unitOfWorkFactory.BeginAsync(cancellationToken).ConfigureAwait(false);
        var waiting = (await conflictRepository.ListAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(conflict => new SyncEntityKey(conflict.EntityType, conflict.EntityId));

        foreach (var conflict in waiting.Values)
        {
            var state = await stateRepository.GetAsync(conflict.EntityType, conflict.EntityId, cancellationToken).ConfigureAwait(false);
            if (state is not { ConflictState: SyncConflictState.Conflicting })
            {
                await stateRepository.UpsertAsync(Conflicting(state, conflict, now), unitOfWork, cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var entityType in Enum.GetValues<SyncEntityType>())
        {
            foreach (var state in await stateRepository.ListByTypeAsync(entityType, cancellationToken).ConfigureAwait(false))
            {
                if (state.ConflictState == SyncConflictState.Conflicting && !waiting.ContainsKey(new SyncEntityKey(entityType, state.EntityId)))
                {
                    await stateRepository.UpsertAsync(
                        SyncVersions.WithoutConflict(state) with { SyncedContentHash = null, LastRemoteDeviceId = null, LastRemoteRevision = null, UpdatedAtUtc = now },
                        unitOfWork, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        if (unitOfWork is not null)
        {
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static SyncEntityState Conflicting(SyncEntityState? state, SyncConflictRecord conflict, DateTimeOffset now) =>
        (state ?? SyncEntityState.CreateNew(conflict.EntityType, conflict.EntityId, now)) with
        {
            ConflictState = SyncConflictState.Conflicting,
            ConflictRemoteDeviceId = conflict.RemoteDeviceId,
            ConflictRemoteRevision = conflict.RemoteRevision,
            ConflictRemoteContentHash = conflict.RemoteContentHash,
            ConflictDetectedAtUtc = conflict.DetectedAtUtc,
            UpdatedAtUtc = now,
        };

    /// <summary>
    /// Phase 26: runs the official price-history exchange (<see cref="IOfficialPriceHistorySync"/>).
    /// A recoverable failure (locked file, offline folder, a busy or failed database transaction) is
    /// counted as an I/O failure so the coordinator's existing bounded backoff retries it; local history
    /// is never touched by a failure because every write is a single all-or-nothing transaction.
    /// </summary>
    private async Task SyncOfficialPriceHistoryAsync(string root, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        if (officialPriceHistorySync is null)
        {
            return;
        }

        OfficialPriceHistorySyncResult result;
        try
        {
            result = await officialPriceHistorySync.RunAsync(root, deviceId, now, token => _gateToFolder.EnterAsync(root, token), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (OfficialPriceHistorySync.IsRecoverable(ex))
        {
            result = OfficialPriceHistorySyncResult.Failed();
        }

        counters.PriceHistory = result;
        counters.IoFailures += result.IoFailures;
        counters.Malformed += result.UnreadableFiles;
    }

    // ----- Drafts: import -----

    private async Task ImportDraftsAsync(string root, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var directory = SyncPathService.GetDraftsDirectoryPath(root);
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(directory, "*.json"))
        {
            using var turn = await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false);

            // Only an exact yyyy-MM-dd.json filename is a canonical draft file — an OneDrive
            // conflict copy or any other stray file is left untouched and silently ignored (§28).
            if (!SyncEntityIdentity.TryParseDraftId(Path.GetFileNameWithoutExtension(file), out var operatingDate))
            {
                continue;
            }

            var readResult = await SyncFileReader.ReadJsonAsync<SyncEnvelope>(
                file,
                SyncEnvelopeSerializer.Options,
                envelope => envelope.SyncSchemaVersion <= SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                cancellationToken).ConfigureAwait(false);

            switch (readResult.Status)
            {
                case SyncFileReadStatus.Success:
                    await ProcessDraftEnvelopeAsync(readResult.Value!, operatingDate, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
                    break;

                case SyncFileReadStatus.Missing:
                    // Disappeared between the directory listing and the read — never inferred as a deletion (§18/§29).
                    break;

                case SyncFileReadStatus.IoError:
                    counters.IoFailures++;
                    break;

                default: // Malformed, UnsupportedVersion — includes a malformed tombstone (§18/§32): never destructive.
                    counters.Malformed++;
                    break;
            }
        }
    }

    private async Task ProcessDraftEnvelopeAsync(
        SyncEnvelope envelope, DateOnly operatingDate, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var entityId = SyncEntityIdentity.ForDraft(operatingDate);
        if (envelope.EntityType != SyncEntityType.AssociateDraft || !string.Equals(envelope.EntityId, entityId, StringComparison.Ordinal))
        {
            // Never trust the filename alone — an envelope claiming the wrong entity/date is rejected, not guessed at.
            counters.Malformed++;
            return;
        }

        AssociateDraftPayload? remotePayload = null;
        string remoteHash = string.Empty;
        string? remotePayloadJson = null;

        if (!envelope.IsDeleted)
        {
            // Phase 18A SEC-001: a structurally-wrong payload (null/non-object, null members, undefined
            // enum) is malformed input like unparseable JSON — never allowed to abort the whole pass.
            try
            {
                remotePayload = envelope.Payload.ValueKind == JsonValueKind.Object
                    ? AssociateDraftPayloadSerializer.Deserialize(envelope.Payload.GetRawText())
                    : null;
            }
            catch (Exception ex) when (SyncPayloadValidator.IsPayloadDecodeFailure(ex))
            {
                remotePayload = null;
            }

            if (remotePayload is null || !SyncPayloadValidator.IsValidDraft(remotePayload))
            {
                counters.Malformed++;
                return;
            }

            remoteHash = SyncContentHash.ComputeDraftHash(remotePayload);
            remotePayloadJson = JsonSerializer.Serialize(remotePayload, DraftPayloadWriteOptions);
        }

        // Phase 18B REL-004: read-decide-write under one write lock (BEGIN IMMEDIATE), the same lock an
        // open editor's conditional save takes — so an editor save can never land between this
        // import's read of the local version and its write (which would silently overwrite it), and
        // this import can never land between an editor's read and write. Every write below goes
        // through this unit of work; the reads use their own connections, which the lock permits.
        await using var unitOfWork = unitOfWorkFactory is null ? null : await unitOfWorkFactory.BeginAsync(cancellationToken).ConfigureAwait(false);

        var localDraft = await draftRepository.GetAsync(operatingDate, cancellationToken).ConfigureAwait(false);
        var state = await stateRepository.GetAsync(SyncEntityType.AssociateDraft, entityId, cancellationToken).ConfigureAwait(false);

        var localHash = localDraft is null ? null : SyncContentHash.ComputeDraftHash(AssociateDraftPayloadSerializer.Deserialize(localDraft.PayloadJson));

        var decision = counters.OwnWhereDeleted(envelope, deviceId, SyncReconciliation.Decide(deviceId, envelope, localDraft is not null, localHash, state, remoteHash));

        switch (decision)
        {
            case SyncImportDecision.Ignored:
                await AfterKnownFileAsync(envelope, remoteHash, state, deviceId, now, unitOfWork, counters, cancellationToken).ConfigureAwait(false);
                break;

            case SyncImportDecision.RemoteOnlyImport:
                await draftRepository.SaveAsync(
                    new AssociateDraft(operatingDate, envelope.PayloadSchemaVersion, remotePayloadJson!, envelope.ModifiedUtc),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.AssociateDraft, entityId, envelope.DeviceId, envelope.Revision, remoteHash, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;

            case SyncImportDecision.Converged:
            {
                await RecordAgreementAsync(SyncEntityType.AssociateDraft, entityId, envelope, remoteHash, recordedConflictMeansTheSame: _ => false, state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Unchanged++;
                break;
            }

            case SyncImportDecision.SafeRemoteUpdate:
            {
                await draftRepository.SaveAsync(
                    new AssociateDraft(operatingDate, envelope.PayloadSchemaVersion, remotePayloadJson!, envelope.ModifiedUtc),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.AssociateDraft, entityId, envelope.DeviceId, envelope.Revision, remoteHash, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;
            }

            case SyncImportDecision.Conflict:
            case SyncImportDecision.LocalDeletionConflict:
                await RecordConflictAsync(SyncEntityType.AssociateDraft, entityId, envelope, remotePayloadJson, remoteHash, isDeleted: false, state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Conflicts++;
                break;

            case SyncImportDecision.RemoteDeletionAlreadyAbsent:
                if (state is not null)
                {
                    await stateRepository.UpsertAsync(
                        state with { LastRemoteDeviceId = envelope.DeviceId, LastRemoteRevision = envelope.Revision, UpdatedAtUtc = now },
                        unitOfWork, cancellationToken).ConfigureAwait(false);
                }
                counters.Unchanged++;
                break;

            case SyncImportDecision.RemoteDeletionSafeApply:
            {
                await draftRepository.DeleteAsync(operatingDate, unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.AssociateDraft, entityId, envelope.DeviceId, envelope.Revision, SyncContentHash.TombstoneMarker, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;
            }

            case SyncImportDecision.RemoteDeletionConflict:
                await RecordConflictAsync(SyncEntityType.AssociateDraft, entityId, envelope, remotePayloadJson: null, remoteHash: null, isDeleted: true, state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Conflicts++;
                break;
        }

        if (unitOfWork is not null)
        {
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (decision is SyncImportDecision.RemoteOnlyImport or SyncImportDecision.SafeRemoteUpdate or SyncImportDecision.RemoteDeletionSafeApply)
        {
            counters.ChangedLocally.Add(new SyncEntityKey(SyncEntityType.AssociateDraft, entityId));
        }
    }

    // ----- Drafts: export -----

    private async Task ExportDraftsAsync(string root, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var dates = await draftRepository.ListSavedDraftDatesAsync(cancellationToken).ConfigureAwait(false);
        var liveEntityIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var date in dates)
        {
            using var turn = await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false);

            var entityId = SyncEntityIdentity.ForDraft(date);
            liveEntityIds.Add(entityId);

            var state = await stateRepository.GetAsync(SyncEntityType.AssociateDraft, entityId, cancellationToken).ConfigureAwait(false);
            if (state?.ConflictState == SyncConflictState.Conflicting)
            {
                // Never export over an unresolved conflict — 16D resolution owns clearing this (§7/§13).
                continue;
            }

            var draft = await draftRepository.GetAsync(date, cancellationToken).ConfigureAwait(false);
            if (draft is null)
            {
                continue;
            }

            var payload = AssociateDraftPayloadSerializer.Deserialize(draft.PayloadJson);
            var hash = SyncContentHash.ComputeDraftHash(payload);

            if (state is not null && string.Equals(state.SyncedContentHash, hash, StringComparison.Ordinal) && !counters.SendAgain.Contains(new SyncEntityKey(state.EntityType, entityId)))
            {
                continue; // Already in sync — no unnecessary rewrite (§6/§15).
            }

            var envelope = new SyncEnvelope
            {
                SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                EntityType = SyncEntityType.AssociateDraft,
                EntityId = entityId,
                DeviceId = deviceId,
                Revision = 0, // numbered when it is published
                ModifiedUtc = draft.UpdatedAt,
                IsDeleted = false,
                PayloadSchemaVersion = draft.SchemaVersion,
                Payload = JsonSerializer.SerializeToElement(payload, DraftPayloadWriteOptions),
            };
            await PublishAsync(SyncPathService.GetDraftFilePath(root, date), envelope, hash, state, now, counters, cancellationToken).ConfigureAwait(false);
        }

        await ExportPendingTombstonesAsync(root, deviceId, now, liveEntityIds, SyncEntityType.AssociateDraft, counters, cancellationToken).ConfigureAwait(false);
    }

    // ----- Notes: import -----

    private async Task ImportNotesAsync(string root, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var directory = SyncPathService.GetNotesDirectoryPath(root);
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(directory, "*.json"))
        {
            using var turn = await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false);

            if (!SyncEntityIdentity.TryParseNoteId(Path.GetFileNameWithoutExtension(file), out var noteId))
            {
                continue; // Not a canonical <guid>.json filename — leave untouched (§28).
            }

            var readResult = await SyncFileReader.ReadJsonAsync<SyncEnvelope>(
                file,
                SyncEnvelopeSerializer.Options,
                envelope => envelope.SyncSchemaVersion <= SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                cancellationToken).ConfigureAwait(false);

            switch (readResult.Status)
            {
                case SyncFileReadStatus.Success:
                    await ProcessNoteEnvelopeAsync(readResult.Value!, noteId, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
                    break;

                case SyncFileReadStatus.Missing:
                    break;

                case SyncFileReadStatus.IoError:
                    counters.IoFailures++;
                    break;

                default:
                    counters.Malformed++;
                    break;
            }
        }
    }

    private async Task ProcessNoteEnvelopeAsync(
        SyncEnvelope envelope, Guid noteId, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var entityId = SyncEntityIdentity.ForNote(noteId);
        if (envelope.EntityType != SyncEntityType.OperationalNote || !string.Equals(envelope.EntityId, entityId, StringComparison.Ordinal))
        {
            counters.Malformed++;
            return;
        }

        OperationalNoteSyncPayload? remotePayload = null;
        string remoteHash = string.Empty;
        string? remotePayloadJson = null;

        if (!envelope.IsDeleted)
        {
            // Phase 18A SEC-001/SEC-002: decode failures of any expected kind, null members, undefined
            // enums, and a payload Id that differs from the file's own note id are all malformed input.
            try
            {
                remotePayload = OperationalNoteSyncPayloadSerializer.Deserialize(envelope.Payload);
            }
            catch (Exception ex) when (SyncPayloadValidator.IsPayloadDecodeFailure(ex))
            {
                remotePayload = null;
            }

            if (remotePayload is null || !SyncPayloadValidator.IsValidNote(remotePayload, noteId))
            {
                counters.Malformed++;
                return;
            }

            remoteHash = SyncContentHash.ComputeNoteHash(remotePayload);
            remotePayloadJson = OperationalNoteSyncPayloadSerializer.Serialize(remotePayload);
        }

        // Phase 18B REL-004: read-decide-write under one write lock (BEGIN IMMEDIATE), the same lock an
        // open editor's conditional save takes — so an editor save can never land between this
        // import's read of the local version and its write (which would silently overwrite it), and
        // this import can never land between an editor's read and write. Every write below goes
        // through this unit of work; the reads use their own connections, which the lock permits.
        await using var unitOfWork = unitOfWorkFactory is null ? null : await unitOfWorkFactory.BeginAsync(cancellationToken).ConfigureAwait(false);

        var localNote = await noteRepository.GetByIdAsync(noteId, cancellationToken).ConfigureAwait(false);
        var state = await stateRepository.GetAsync(SyncEntityType.OperationalNote, entityId, cancellationToken).ConfigureAwait(false);

        var localHash = localNote is null ? null : SyncContentHash.ComputeNoteHash(OperationalNoteSyncPayload.FromDomain(localNote));

        var decision = counters.OwnWhereDeleted(envelope, deviceId, SyncReconciliation.Decide(deviceId, envelope, localNote is not null, localHash, state, remoteHash));

        switch (decision)
        {
            case SyncImportDecision.Ignored:
                await AfterKnownFileAsync(envelope, remoteHash, state, deviceId, now, unitOfWork, counters, cancellationToken).ConfigureAwait(false);
                break;

            case SyncImportDecision.RemoteOnlyImport:
                await noteRepository.AddAsync(remotePayload!.ToDomain(), unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.OperationalNote, entityId, envelope.DeviceId, envelope.Revision, remoteHash, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;

            case SyncImportDecision.Converged:
            {
                await RecordAgreementAsync(SyncEntityType.OperationalNote, entityId, envelope, remoteHash, recordedConflictMeansTheSame: _ => false, state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Unchanged++;
                break;
            }

            case SyncImportDecision.SafeRemoteUpdate:
            {
                await noteRepository.UpdateAsync(remotePayload!.ToDomain(), unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.OperationalNote, entityId, envelope.DeviceId, envelope.Revision, remoteHash, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;
            }

            case SyncImportDecision.Conflict:
            case SyncImportDecision.LocalDeletionConflict:
                await RecordConflictAsync(SyncEntityType.OperationalNote, entityId, envelope, remotePayloadJson, remoteHash, isDeleted: false, state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Conflicts++;
                break;

            case SyncImportDecision.RemoteDeletionAlreadyAbsent:
                if (state is not null)
                {
                    await stateRepository.UpsertAsync(
                        state with { LastRemoteDeviceId = envelope.DeviceId, LastRemoteRevision = envelope.Revision, UpdatedAtUtc = now },
                        unitOfWork, cancellationToken).ConfigureAwait(false);
                }
                counters.Unchanged++;
                break;

            case SyncImportDecision.RemoteDeletionSafeApply:
            {
                await noteRepository.DeleteAsync(noteId, unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.OperationalNote, entityId, envelope.DeviceId, envelope.Revision, SyncContentHash.TombstoneMarker, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;
            }

            case SyncImportDecision.RemoteDeletionConflict:
                await RecordConflictAsync(SyncEntityType.OperationalNote, entityId, envelope, remotePayloadJson: null, remoteHash: null, isDeleted: true, state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Conflicts++;
                break;
        }

        if (unitOfWork is not null)
        {
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (decision is SyncImportDecision.RemoteOnlyImport or SyncImportDecision.SafeRemoteUpdate or SyncImportDecision.RemoteDeletionSafeApply)
        {
            counters.ChangedLocally.Add(new SyncEntityKey(SyncEntityType.OperationalNote, entityId));
        }
    }

    // ----- Notes: export -----

    private async Task ExportNotesAsync(string root, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var notes = await noteRepository.ListAsync(cancellationToken).ConfigureAwait(false);
        var liveEntityIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var note in notes)
        {
            using var turn = await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false);

            var entityId = SyncEntityIdentity.ForNote(note.Id);
            liveEntityIds.Add(entityId);

            var state = await stateRepository.GetAsync(SyncEntityType.OperationalNote, entityId, cancellationToken).ConfigureAwait(false);
            if (state?.ConflictState == SyncConflictState.Conflicting)
            {
                continue;
            }

            var payload = OperationalNoteSyncPayload.FromDomain(note);
            var hash = SyncContentHash.ComputeNoteHash(payload);

            if (state is not null && string.Equals(state.SyncedContentHash, hash, StringComparison.Ordinal) && !counters.SendAgain.Contains(new SyncEntityKey(state.EntityType, entityId)))
            {
                continue;
            }

            var envelope = new SyncEnvelope
            {
                SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                EntityType = SyncEntityType.OperationalNote,
                EntityId = entityId,
                DeviceId = deviceId,
                Revision = 0, // numbered when it is published
                ModifiedUtc = note.UpdatedAtUtc,
                IsDeleted = false,
                PayloadSchemaVersion = OperationalNoteSyncPayload.CurrentSchemaVersion,
                Payload = JsonSerializer.SerializeToElement(payload, OperationalNoteSyncPayloadSerializer.Options),
            };
            await PublishAsync(SyncPathService.GetOperationalNoteFilePath(root, note.Id), envelope, hash, state, now, counters, cancellationToken).ConfigureAwait(false);
        }

        await ExportPendingTombstonesAsync(root, deviceId, now, liveEntityIds, SyncEntityType.OperationalNote, counters, cancellationToken).ConfigureAwait(false);
    }

    // ----- Monthly ERT: import (Phase 17B — mirrors Notes exactly: mutable, tombstone-capable, one JSON blob) -----

    private async Task ImportMonthlyErtsAsync(string root, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var directory = SyncPathService.GetMonthlyErtsDirectoryPath(root);
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(directory, "*.json"))
        {
            using var turn = await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false);

            if (!SyncEntityIdentity.TryParseMonthlyErtId(Path.GetFileNameWithoutExtension(file), out var year, out var month))
            {
                continue; // Not a canonical <yyyy-MM>.json filename — leave untouched (§28).
            }

            var readResult = await SyncFileReader.ReadJsonAsync<SyncEnvelope>(
                file,
                SyncEnvelopeSerializer.Options,
                envelope => envelope.SyncSchemaVersion <= SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                cancellationToken).ConfigureAwait(false);

            switch (readResult.Status)
            {
                case SyncFileReadStatus.Success:
                    await ProcessMonthlyErtEnvelopeAsync(readResult.Value!, year, month, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
                    break;

                case SyncFileReadStatus.Missing:
                    break;

                case SyncFileReadStatus.IoError:
                    counters.IoFailures++;
                    break;

                default:
                    counters.Malformed++;
                    break;
            }
        }
    }

    private async Task ProcessMonthlyErtEnvelopeAsync(
        SyncEnvelope envelope, int year, int month, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var entityId = SyncEntityIdentity.ForMonthlyErt(year, month);
        if (envelope.EntityType != SyncEntityType.MonthlyErt || !string.Equals(envelope.EntityId, entityId, StringComparison.Ordinal))
        {
            counters.Malformed++;
            return;
        }

        MonthlyErtSyncPayload? remotePayload = null;
        string remoteHash = string.Empty;

        if (!envelope.IsDeleted)
        {
            // Phase 18A SEC-001/SEC-002: see ProcessNoteEnvelopeAsync — the payload's Year/Month must
            // match the file's own identity.
            try
            {
                remotePayload = MonthlyErtSyncPayloadSerializer.Deserialize(envelope.Payload);
            }
            catch (Exception ex) when (SyncPayloadValidator.IsPayloadDecodeFailure(ex))
            {
                remotePayload = null;
            }

            if (remotePayload is null || !SyncPayloadValidator.IsValidMonthlyErt(remotePayload, year, month))
            {
                counters.Malformed++;
                return;
            }

            remoteHash = SyncContentHash.ComputeMonthlyErtHash(remotePayload);
        }

        // Phase 18B REL-004: read-decide-write under one write lock (BEGIN IMMEDIATE), the same lock an
        // open editor's conditional save takes — so an editor save can never land between this
        // import's read of the local version and its write (which would silently overwrite it), and
        // this import can never land between an editor's read and write. Every write below goes
        // through this unit of work; the reads use their own connections, which the lock permits.
        await using var unitOfWork = unitOfWorkFactory is null ? null : await unitOfWorkFactory.BeginAsync(cancellationToken).ConfigureAwait(false);

        var localConfiguration = await monthlyErtRepository.GetAsync(year, month, cancellationToken).ConfigureAwait(false);
        var state = await stateRepository.GetAsync(SyncEntityType.MonthlyErt, entityId, cancellationToken).ConfigureAwait(false);

        var localHash = localConfiguration is null ? null : SyncContentHash.ComputeMonthlyErtHash(MonthlyErtSyncPayload.FromDomain(localConfiguration));

        // Phase 31B: the same rides in a different order (or a different edit time) is agreement, not a conflict.
        var localSemanticHash = localConfiguration is null ? null : SyncContentHash.ComputeMonthlyErtSemanticHash(MonthlyErtSyncPayload.FromDomain(localConfiguration));
        var remoteSemanticHash = remotePayload is null ? null : SyncContentHash.ComputeMonthlyErtSemanticHash(remotePayload);

        var decision = counters.OwnWhereDeleted(envelope, deviceId, SyncReconciliation.Decide(deviceId, envelope, localConfiguration is not null, localHash, state, remoteHash, localSemanticHash, remoteSemanticHash));

        switch (decision)
        {
            case SyncImportDecision.Ignored:
                await AfterKnownFileAsync(envelope, remoteHash, state, deviceId, now, unitOfWork, counters, cancellationToken).ConfigureAwait(false);
                break;

            case SyncImportDecision.RemoteOnlyImport:
                await monthlyErtRepository.UpsertAsync(remotePayload!.ToDomain(), unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.MonthlyErt, entityId, envelope.DeviceId, envelope.Revision, remoteHash, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;

            case SyncImportDecision.Converged:
            {
                // The local bytes are the agreed baseline, so this device's own ride order is never re-exported or replaced.
                await RecordAgreementAsync(
                    SyncEntityType.MonthlyErt, entityId, envelope, localHash ?? remoteHash,
                    recordedConflict => IsSemanticallySameAsLocal(recordedConflict, localSemanticHash, json => SyncContentHash.ComputeMonthlyErtSemanticHash(MonthlyErtSyncPayloadSerializer.Deserialize(json))),
                    state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Unchanged++;
                break;
            }

            case SyncImportDecision.SafeRemoteUpdate:
            {
                await monthlyErtRepository.UpsertAsync(remotePayload!.ToDomain(), unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.MonthlyErt, entityId, envelope.DeviceId, envelope.Revision, remoteHash, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;
            }

            case SyncImportDecision.Conflict:
            case SyncImportDecision.LocalDeletionConflict:
                await RecordConflictAsync(SyncEntityType.MonthlyErt, entityId, envelope, remotePayload is null ? null : MonthlyErtSyncPayloadSerializer.Serialize(remotePayload), remoteHash, isDeleted: false, state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Conflicts++;
                break;

            case SyncImportDecision.RemoteDeletionAlreadyAbsent:
                if (state is not null)
                {
                    await stateRepository.UpsertAsync(
                        state with { LastRemoteDeviceId = envelope.DeviceId, LastRemoteRevision = envelope.Revision, UpdatedAtUtc = now },
                        unitOfWork, cancellationToken).ConfigureAwait(false);
                }
                counters.Unchanged++;
                break;

            case SyncImportDecision.RemoteDeletionSafeApply:
            {
                await monthlyErtRepository.DeleteAsync(year, month, unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.MonthlyErt, entityId, envelope.DeviceId, envelope.Revision, SyncContentHash.TombstoneMarker, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;
            }

            case SyncImportDecision.RemoteDeletionConflict:
                await RecordConflictAsync(SyncEntityType.MonthlyErt, entityId, envelope, remotePayloadJson: null, remoteHash: null, isDeleted: true, state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Conflicts++;
                break;
        }

        if (unitOfWork is not null)
        {
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (decision is SyncImportDecision.RemoteOnlyImport or SyncImportDecision.SafeRemoteUpdate or SyncImportDecision.RemoteDeletionSafeApply)
        {
            counters.ChangedLocally.Add(new SyncEntityKey(SyncEntityType.MonthlyErt, entityId));
        }
    }

    // ----- Monthly ERT: export -----

    private async Task ExportMonthlyErtsAsync(string root, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var configurations = await monthlyErtRepository.ListAsync(cancellationToken).ConfigureAwait(false);
        var liveEntityIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var configuration in configurations)
        {
            using var turn = await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false);

            var entityId = SyncEntityIdentity.ForMonthlyErt(configuration.Year, configuration.Month);
            liveEntityIds.Add(entityId);

            var state = await stateRepository.GetAsync(SyncEntityType.MonthlyErt, entityId, cancellationToken).ConfigureAwait(false);
            if (state?.ConflictState == SyncConflictState.Conflicting)
            {
                continue;
            }

            var payload = MonthlyErtSyncPayload.FromDomain(configuration);
            var hash = SyncContentHash.ComputeMonthlyErtHash(payload);

            if (state is not null && string.Equals(state.SyncedContentHash, hash, StringComparison.Ordinal) && !counters.SendAgain.Contains(new SyncEntityKey(state.EntityType, entityId)))
            {
                continue;
            }

            var envelope = new SyncEnvelope
            {
                SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                EntityType = SyncEntityType.MonthlyErt,
                EntityId = entityId,
                DeviceId = deviceId,
                Revision = 0, // numbered when it is published
                ModifiedUtc = configuration.ModifiedUtc,
                IsDeleted = false,
                PayloadSchemaVersion = MonthlyErtSyncPayload.CurrentSchemaVersion,
                Payload = JsonSerializer.SerializeToElement(payload, MonthlyErtSyncPayloadSerializer.Options),
            };
            await PublishAsync(SyncPathService.GetMonthlyErtFilePath(root, configuration.Year, configuration.Month), envelope, hash, state, now, counters, cancellationToken).ConfigureAwait(false);
        }

        await ExportPendingTombstonesAsync(root, deviceId, now, liveEntityIds, SyncEntityType.MonthlyErt, counters, cancellationToken).ConfigureAwait(false);
    }

    // ----- ERT date override: import (mirrors Monthly ERT above) -----

    private async Task ImportErtDateOverridesAsync(string root, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var directory = SyncPathService.GetErtDateOverridesDirectoryPath(root);
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(directory, "*.json"))
        {
            using var turn = await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false);

            if (!SyncEntityIdentity.TryParseErtDateOverrideId(Path.GetFileNameWithoutExtension(file), out var operatingDate))
            {
                continue;
            }

            var readResult = await SyncFileReader.ReadJsonAsync<SyncEnvelope>(
                file,
                SyncEnvelopeSerializer.Options,
                envelope => envelope.SyncSchemaVersion <= SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                cancellationToken).ConfigureAwait(false);

            switch (readResult.Status)
            {
                case SyncFileReadStatus.Success:
                    await ProcessErtDateOverrideEnvelopeAsync(readResult.Value!, operatingDate, deviceId, now, counters, cancellationToken).ConfigureAwait(false);
                    break;

                case SyncFileReadStatus.Missing:
                    break;

                case SyncFileReadStatus.IoError:
                    counters.IoFailures++;
                    break;

                default:
                    counters.Malformed++;
                    break;
            }
        }
    }

    private async Task ProcessErtDateOverrideEnvelopeAsync(
        SyncEnvelope envelope, DateOnly operatingDate, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var entityId = SyncEntityIdentity.ForErtDateOverride(operatingDate);
        if (envelope.EntityType != SyncEntityType.ErtDateOverride || !string.Equals(envelope.EntityId, entityId, StringComparison.Ordinal))
        {
            counters.Malformed++;
            return;
        }

        ErtDateOverrideSyncPayload? remotePayload = null;
        string remoteHash = string.Empty;

        if (!envelope.IsDeleted)
        {
            // Phase 18A SEC-001/SEC-002: see ProcessNoteEnvelopeAsync — the payload's OperatingDate must
            // match the file's own identity.
            try
            {
                remotePayload = ErtDateOverrideSyncPayloadSerializer.Deserialize(envelope.Payload);
            }
            catch (Exception ex) when (SyncPayloadValidator.IsPayloadDecodeFailure(ex))
            {
                remotePayload = null;
            }

            if (remotePayload is null || !SyncPayloadValidator.IsValidErtDateOverride(remotePayload, operatingDate))
            {
                counters.Malformed++;
                return;
            }

            remoteHash = SyncContentHash.ComputeErtDateOverrideHash(remotePayload);
        }

        // Phase 18B REL-004: read-decide-write under one write lock (BEGIN IMMEDIATE), the same lock an
        // open editor's conditional save takes — so an editor save can never land between this
        // import's read of the local version and its write (which would silently overwrite it), and
        // this import can never land between an editor's read and write. Every write below goes
        // through this unit of work; the reads use their own connections, which the lock permits.
        await using var unitOfWork = unitOfWorkFactory is null ? null : await unitOfWorkFactory.BeginAsync(cancellationToken).ConfigureAwait(false);

        var localOverride = await ertDateOverrideRepository.GetAsync(operatingDate, cancellationToken).ConfigureAwait(false);
        var state = await stateRepository.GetAsync(SyncEntityType.ErtDateOverride, entityId, cancellationToken).ConfigureAwait(false);

        var localHash = localOverride is null ? null : SyncContentHash.ComputeErtDateOverrideHash(ErtDateOverrideSyncPayload.FromDomain(localOverride));

        // Phase 31B: see ProcessMonthlyErtEnvelopeAsync — order-independent ride comparison.
        var localSemanticHash = localOverride is null ? null : SyncContentHash.ComputeErtDateOverrideSemanticHash(ErtDateOverrideSyncPayload.FromDomain(localOverride));
        var remoteSemanticHash = remotePayload is null ? null : SyncContentHash.ComputeErtDateOverrideSemanticHash(remotePayload);

        var decision = counters.OwnWhereDeleted(envelope, deviceId, SyncReconciliation.Decide(deviceId, envelope, localOverride is not null, localHash, state, remoteHash, localSemanticHash, remoteSemanticHash));

        switch (decision)
        {
            case SyncImportDecision.Ignored:
                await AfterKnownFileAsync(envelope, remoteHash, state, deviceId, now, unitOfWork, counters, cancellationToken).ConfigureAwait(false);
                break;

            case SyncImportDecision.RemoteOnlyImport:
                await ertDateOverrideRepository.UpsertAsync(remotePayload!.ToDomain(), unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.ErtDateOverride, entityId, envelope.DeviceId, envelope.Revision, remoteHash, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;

            case SyncImportDecision.Converged:
            {
                // The local bytes are the agreed baseline, so this device's own ride order is never re-exported or replaced.
                await RecordAgreementAsync(
                    SyncEntityType.ErtDateOverride, entityId, envelope, localHash ?? remoteHash,
                    recordedConflict => IsSemanticallySameAsLocal(recordedConflict, localSemanticHash, json => SyncContentHash.ComputeErtDateOverrideSemanticHash(ErtDateOverrideSyncPayloadSerializer.Deserialize(json))),
                    state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Unchanged++;
                break;
            }

            case SyncImportDecision.SafeRemoteUpdate:
            {
                await ertDateOverrideRepository.UpsertAsync(remotePayload!.ToDomain(), unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.ErtDateOverride, entityId, envelope.DeviceId, envelope.Revision, remoteHash, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;
            }

            case SyncImportDecision.Conflict:
            case SyncImportDecision.LocalDeletionConflict:
                await RecordConflictAsync(SyncEntityType.ErtDateOverride, entityId, envelope, remotePayload is null ? null : ErtDateOverrideSyncPayloadSerializer.Serialize(remotePayload), remoteHash, isDeleted: false, state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Conflicts++;
                break;

            case SyncImportDecision.RemoteDeletionAlreadyAbsent:
                if (state is not null)
                {
                    await stateRepository.UpsertAsync(
                        state with { LastRemoteDeviceId = envelope.DeviceId, LastRemoteRevision = envelope.Revision, UpdatedAtUtc = now },
                        unitOfWork, cancellationToken).ConfigureAwait(false);
                }
                counters.Unchanged++;
                break;

            case SyncImportDecision.RemoteDeletionSafeApply:
            {
                await ertDateOverrideRepository.DeleteAsync(operatingDate, unitOfWork, cancellationToken).ConfigureAwait(false);
                await stateRepository.UpsertAsync(
                    SyncVersions.Received(state, SyncEntityType.ErtDateOverride, entityId, envelope.DeviceId, envelope.Revision, SyncContentHash.TombstoneMarker, now),
                    unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Imported++;
                break;
            }

            case SyncImportDecision.RemoteDeletionConflict:
                await RecordConflictAsync(SyncEntityType.ErtDateOverride, entityId, envelope, remotePayloadJson: null, remoteHash: null, isDeleted: true, state, now, unitOfWork, cancellationToken).ConfigureAwait(false);
                counters.Conflicts++;
                break;
        }

        if (unitOfWork is not null)
        {
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (decision is SyncImportDecision.RemoteOnlyImport or SyncImportDecision.SafeRemoteUpdate or SyncImportDecision.RemoteDeletionSafeApply)
        {
            counters.ChangedLocally.Add(new SyncEntityKey(SyncEntityType.ErtDateOverride, entityId));
        }
    }

    // ----- ERT date override: export -----

    private async Task ExportErtDateOverridesAsync(string root, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var overrides = await ertDateOverrideRepository.ListAsync(cancellationToken).ConfigureAwait(false);
        var liveEntityIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var dateOverride in overrides)
        {
            using var turn = await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false);

            var entityId = SyncEntityIdentity.ForErtDateOverride(dateOverride.OperatingDate);
            liveEntityIds.Add(entityId);

            var state = await stateRepository.GetAsync(SyncEntityType.ErtDateOverride, entityId, cancellationToken).ConfigureAwait(false);
            if (state?.ConflictState == SyncConflictState.Conflicting)
            {
                continue;
            }

            var payload = ErtDateOverrideSyncPayload.FromDomain(dateOverride);
            var hash = SyncContentHash.ComputeErtDateOverrideHash(payload);

            if (state is not null && string.Equals(state.SyncedContentHash, hash, StringComparison.Ordinal) && !counters.SendAgain.Contains(new SyncEntityKey(state.EntityType, entityId)))
            {
                continue;
            }

            var envelope = new SyncEnvelope
            {
                SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                EntityType = SyncEntityType.ErtDateOverride,
                EntityId = entityId,
                DeviceId = deviceId,
                Revision = 0, // numbered when it is published
                ModifiedUtc = dateOverride.ModifiedUtc,
                IsDeleted = false,
                PayloadSchemaVersion = ErtDateOverrideSyncPayload.CurrentSchemaVersion,
                Payload = JsonSerializer.SerializeToElement(payload, ErtDateOverrideSyncPayloadSerializer.Options),
            };
            await PublishAsync(SyncPathService.GetErtDateOverrideFilePath(root, dateOverride.OperatingDate), envelope, hash, state, now, counters, cancellationToken).ConfigureAwait(false);
        }

        await ExportPendingTombstonesAsync(root, deviceId, now, liveEntityIds, SyncEntityType.ErtDateOverride, counters, cancellationToken).ConfigureAwait(false);
    }

    // ----- History: import (Phase 16E §11-§19) -----

    /// <summary>
    /// Scans <c>history/</c> for canonical <c>&lt;yyyy-MM-dd&gt;-&lt;guid&gt;.json</c> files (Phase 16E
    /// §5/§6) and processes each valid one. An unexpected filename (an OneDrive conflict copy, a stray
    /// file, anything that doesn't match the exact naming <see cref="SyncPathService.TryParseHistoryFileName"/>
    /// expects — including an orphan <c>.pdf</c> with no JSON, which this loop never even looks for,
    /// §18) is silently left untouched, mirroring drafts/notes' own §28 rule.
    /// </summary>
    private async Task ImportHistoryAsync(string root, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var directory = SyncPathService.GetHistoryDirectoryPath(root);
        if (!Directory.Exists(directory))
        {
            return;
        }

        counters.HistoryFileNames = Directory.GetFiles(directory);

        // Phase 18B PERF-001: one blob-free metadata query per pass (never pdf_bytes), used only to
        // decide whether an already-held record's remote PDF must be re-read.
        var localMetadataById = (await finalizedPassdownRepository.ListForSyncAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(item => item.Id);
        var versions = finalizedVersionRepository is null
            ? []
            : (await finalizedVersionRepository.ListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(version => version.Identity);

        foreach (var file in Directory.GetFiles(directory, "*.json"))
        {
            using var turn = await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false);

            if (!SyncPathService.TryParseHistoryFileName(Path.GetFileNameWithoutExtension(file), out var fileDate, out var fileId))
            {
                continue;
            }

            var readResult = await SyncFileReader.ReadJsonAsync<SyncEnvelope>(
                file,
                SyncEnvelopeSerializer.Options,
                envelope => envelope.SyncSchemaVersion <= SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                cancellationToken).ConfigureAwait(false);

            switch (readResult.Status)
            {
                case SyncFileReadStatus.Success:
                    await ProcessHistoryEnvelopeAsync(readResult.Value!, root, fileDate, fileId, deviceId, now, localMetadataById, versions, counters, cancellationToken).ConfigureAwait(false);
                    break;

                case SyncFileReadStatus.Missing:
                    // Disappeared between the directory listing and the read — never inferred as anything (§19).
                    break;

                case SyncFileReadStatus.IoError:
                    counters.IoFailures++;
                    break;

                default: // Malformed, UnsupportedVersion — never destructive (§19).
                    counters.Malformed++;
                    break;
            }
        }
    }

    private async Task ProcessHistoryEnvelopeAsync(
        SyncEnvelope envelope, string root, DateOnly fileDate, Guid fileId, Guid deviceId, DateTimeOffset now,
        IReadOnlyDictionary<Guid, FinalizedPassdownSyncMetadata> localMetadataById, IReadOnlyDictionary<FinalizedVersionIdentity, FinalizedVersionSummary> versions,
        Counters counters, CancellationToken cancellationToken)
    {
        var entityId = SyncEntityIdentity.ForFinalizedPassdown(fileId);

        // Never trust the filename alone — an envelope claiming the wrong entity/type, a tombstone
        // (History has no deletion model, §20), or missing its content hash is rejected, not guessed at.
        if (envelope.EntityType != SyncEntityType.FinalizedPassdown
            || !string.Equals(envelope.EntityId, entityId, StringComparison.Ordinal)
            || envelope.IsDeleted
            || string.IsNullOrEmpty(envelope.ContentHash))
        {
            counters.Malformed++;
            return;
        }

        if (envelope.DeviceId == deviceId && localMetadataById.ContainsKey(fileId))
        {
            // Our own previously exported pair, read back during this pass's scan — never a remote change. Without its record here it is taken back
            // like another computer's: the database was lost, or replaced by an older copy. History knows no deletion, so nothing deleted returns.
            counters.HistoryUnchanged++;
            counters.Unchanged++;
            return;
        }

        FinalizedPassdownSyncPayload? payload;
        try
        {
            payload = FinalizedPassdownSyncPayloadSerializer.Deserialize(envelope.Payload);
        }
        catch (Exception ex) when (SyncPayloadValidator.IsPayloadDecodeFailure(ex))
        {
            payload = null;
        }

        // Phase 18A SEC-001: a null SnapshotJson/hash would otherwise throw ArgumentException from the
        // snapshot serializer below, outside its catch, and abort the whole sync pass.
        if (payload is null || !SyncPayloadValidator.IsValidFinalizedPassdown(payload))
        {
            counters.Malformed++;
            return;
        }

        if (payload.Id != fileId
            || payload.PassdownDate != fileDate
            || !string.Equals(payload.ContentHash, envelope.ContentHash, StringComparison.Ordinal))
        {
            // Identity/hash mismatch between filename, envelope, and payload — never trusted (§19).
            counters.Malformed++;
            return;
        }

        try
        {
            FinalizedPassdownSnapshotSerializer.Deserialize(payload.SnapshotJson);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            counters.Malformed++;
            return;
        }

        if (!string.Equals(FinalizedPassdownSnapshotSerializer.ComputeContentHash(payload.SnapshotJson), payload.ContentHash, StringComparison.Ordinal))
        {
            // The stored snapshot text and the claimed content hash disagree — corrupt, never trusted (§19).
            counters.Malformed++;
            return;
        }

        // From here on the text is known to be good. Whatever is wrong with the PDF, the version is kept (docs/finalized-history-preservation.md).
        var received = new ReceivedVersion(envelope, payload, localMetadataById.TryGetValue(fileId, out var own) && own.Identity == payload.ToIdentity(), versions.GetValueOrDefault(payload.ToIdentity()));

        // Kept with its PDF, and the date or id is taken, so it can't become this computer's record: the folder has nothing more to give.
        var needsNoPdf = received.Known is { PdfState: FinalizedVersionPdfState.Kept }
            && (localMetadataById.ContainsKey(fileId) || localMetadataById.Values.Any(item => item.PassdownDate == fileDate));

        var pdfPath = SyncPathService.GetHistoryPdfFilePath(root, fileDate, fileId);
        if (!needsNoPdf && !File.Exists(pdfPath))
        {
            await KeepTextAsync(received, FinalizedVersionPdfState.Missing, now, counters, cancellationToken).ConfigureAwait(false);

            // JSON without its PDF companion yet — never import an incomplete pair (§16). Retried
            // automatically once the PDF appears; the JSON file itself is left untouched either way.
            counters.HistoryIncomplete++;
            return;
        }

        FileInfo pdfInfo;
        try
        {
            pdfInfo = new FileInfo(pdfPath);
            pdfInfo.Refresh();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await KeepTextAsync(received, FinalizedVersionPdfState.Missing, now, counters, cancellationToken).ConfigureAwait(false);
            counters.IoFailures++;
            return;
        }

        if (await CanSkipPdfRevalidation(envelope, payload, entityId, fileId, pdfPath, pdfInfo, localMetadataById, cancellationToken).ConfigureAwait(false))
        {
            // Phase 18B PERF-001: this exact remote record was already byte-validated and imported (or
            // converged) by this device, the local immutable copy is the one in use, and nothing about
            // the remote file suggests it changed — re-reading/hashing it would not change any outcome.
            counters.HistoryPdfRevalidationsSkipped++;
            counters.HistoryUnchanged++;
            counters.Unchanged++;
            return;
        }

        byte[]? pdfBytes = null;
        if (!needsNoPdf)
        {
            pdfBytes = await ReadDeclaredPdfAsync(received, pdfPath, pdfInfo, now, counters, cancellationToken).ConfigureAwait(false);
            if (pdfBytes is null)
            {
                return;
            }
        }

        var localById = await finalizedPassdownRepository.GetByIdAsync(fileId, cancellationToken).ConfigureAwait(false);
        var localContentHashForSameId = localById?.ContentHash;
        var localExistsForSameDate = localById is null
            && await finalizedPassdownRepository.ExistsForDateAsync(fileDate, cancellationToken).ConfigureAwait(false);

        var decision = FinalizedPassdownSyncReconciliation.Decide(deviceId, envelope.DeviceId, envelope.ContentHash, localContentHashForSameId, localExistsForSameDate);

        switch (decision)
        {
            case FinalizedPassdownSyncDecision.Ignored:
                counters.HistoryUnchanged++;
                counters.Unchanged++;
                break;

            case FinalizedPassdownSyncDecision.RemoteOnlyImport:
            {
                var record = payload.ToDomain(pdfBytes!); // read above: a date that is free never skips it
                try
                {
                    // A dedicated immutable-import path (Phase 16E §11) — never the normal finalization
                    // workflow, which would recompute the snapshot/hash from live data and could mutate
                    // timestamps/content. This inserts the exact frozen bytes as-is, preserving identity.
                    await finalizedPassdownRepository.AddAsync(record, cancellationToken).ConfigureAwait(false);
                }
                catch (SqliteException)
                {
                    // Defensive only: a genuine local finalization for this exact date could theoretically
                    // race this import between the checks above and this insert. Never crashes the pass;
                    // simply retried (and re-evaluated fresh) next time.
                    counters.IoFailures++;
                    return;
                }

                await stateRepository.UpsertAsync(
                    SyncEntityState.CreateNew(SyncEntityType.FinalizedPassdown, entityId, now) with
                    {
                        SyncedRevision = 1,
                        SyncedContentHash = envelope.ContentHash,
                        LastRemoteDeviceId = envelope.DeviceId,
                        LastRemoteRevision = envelope.Revision,
                    },
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                counters.HistoryImported++;
                counters.HistoryRecovered += envelope.DeviceId == deviceId ? 1 : 0;
                counters.Imported++;
                break;
            }

            case FinalizedPassdownSyncDecision.Converged:
            {
                // The same id and text. If anything else differs, the PDF above all, it is a version of its own and kept; the own record stays as it is.
                var state = await stateRepository.GetAsync(SyncEntityType.FinalizedPassdown, entityId, cancellationToken).ConfigureAwait(false);
                if (!await KeepWithAsync(received, pdfBytes, now, counters, unitOfWork => stateRepository.UpsertAsync(
                    (state ?? SyncEntityState.CreateNew(SyncEntityType.FinalizedPassdown, entityId, now)) with
                    {
                        SyncedRevision = 1,
                        SyncedContentHash = envelope.ContentHash,
                        LastRemoteDeviceId = envelope.DeviceId,
                        LastRemoteRevision = envelope.Revision,
                        UpdatedAtUtc = now,
                    },
                    unitOfWork, cancellationToken), cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                counters.HistoryUnchanged++;
                counters.Unchanged++;
                break;
            }

            case FinalizedPassdownSyncDecision.ImmutableConflict:
            {
                // Same Guid, different content — never expected in practice (two devices cannot mint the
                // same finalization id independently), but never silently overwritten either side if it
                // somehow occurs (Phase 16E §13). Keyed by the shared id, so this local record's own
                // export is also paused (never re-exported over an unresolved conflict).
                var state = await stateRepository.GetAsync(SyncEntityType.FinalizedPassdown, entityId, cancellationToken).ConfigureAwait(false);
                if (!await KeepWithAsync(received, pdfBytes, now, counters, unitOfWork => RecordConflictAsync(
                    SyncEntityType.FinalizedPassdown, entityId, envelope, FinalizedPassdownSyncPayloadSerializer.Serialize(payload), envelope.ContentHash, isDeleted: false, state, now, unitOfWork, cancellationToken),
                    cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                counters.HistoryConflicts++;
                counters.Conflicts++;
                break;
            }

            case FinalizedPassdownSyncDecision.DualFinalizationConflict:
            {
                // Two devices independently finalized the same operating date under different ids (Phase
                // 16E §14). Deliberately keyed by the REMOTE record's own entity id, not the local
                // record's — the local finalized passdown is a legitimate, distinct record that must keep
                // syncing normally; only this specific remote record is flagged as needing review, and
                // both source artifacts (the local file this device already exported, and the remote file
                // untouched in the shared folder) are preserved as-is (never mutated, never deleted).
                var state = await stateRepository.GetAsync(SyncEntityType.FinalizedPassdown, entityId, cancellationToken).ConfigureAwait(false);
                if (!await KeepWithAsync(received, pdfBytes, now, counters, unitOfWork => RecordConflictAsync(
                    SyncEntityType.FinalizedPassdown, entityId, envelope, FinalizedPassdownSyncPayloadSerializer.Serialize(payload), envelope.ContentHash, isDeleted: false, state, now, unitOfWork, cancellationToken),
                    cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                counters.HistoryConflicts++;
                counters.Conflicts++;
                break;
            }
        }
    }

    /// <summary>
    /// Phase 18B PERF-001: whether a remote history PDF may be left unread this pass. Every condition
    /// must hold; anything uncertain falls through to the full read + SHA-256 + size check:
    /// <list type="number">
    /// <item>A local record with this exact id and content hash already exists, and the remote JSON
    /// declares exactly the local frozen PDF's SHA-256 and size (the decision can only be
    /// <see cref="FinalizedPassdownSyncDecision.Converged"/>, which never uses the remote bytes — the
    /// local immutable copy, itself hash-verified when it was imported, stays authoritative).</item>
    /// <item>This device's sync state records that exact remote envelope (device + revision + content
    /// hash) as already imported/converged — only ever written after a successful byte validation —
    /// and the entity is not in conflict.</item>
    /// <item>The remote PDF's current length equals the payload's declared size.</item>
    /// <item>If this process already validated the file, its length and last-write time are unchanged
    /// since. (Metadata is only ever a reason to re-read, never proof that the bytes are right.)</item>
    /// </list>
    /// A remote record not yet held locally is always fully validated, so no forged length/timestamp
    /// can get unverified bytes imported.
    /// </summary>
    private async Task<bool> CanSkipPdfRevalidation(
        SyncEnvelope envelope, FinalizedPassdownSyncPayload payload, string entityId, Guid fileId, string pdfPath, FileInfo pdfInfo,
        IReadOnlyDictionary<Guid, FinalizedPassdownSyncMetadata> localMetadataById, CancellationToken cancellationToken)
    {
        if (!localMetadataById.TryGetValue(fileId, out var local) || local.Identity != payload.ToIdentity())
        {
            return false;
        }

        if (!pdfInfo.Exists || pdfInfo.Length != payload.PdfSizeBytes)
        {
            return false;
        }

        if (_validatedHistoryPdfs.TryGetValue(pdfPath, out var validated)
            && (validated.Length != pdfInfo.Length || validated.LastWriteUtc != pdfInfo.LastWriteTimeUtc))
        {
            return false;
        }

        var state = await stateRepository.GetAsync(SyncEntityType.FinalizedPassdown, entityId, cancellationToken).ConfigureAwait(false);
        return state is not null
            && state.ConflictState != SyncConflictState.Conflicting
            && string.Equals(state.SyncedContentHash, envelope.ContentHash, StringComparison.Ordinal)
            && state.LastRemoteDeviceId == envelope.DeviceId
            && state.LastRemoteRevision == envelope.Revision;
    }

    /// <param name="IsOwnRecord">Exactly the record this computer already has for the date; not a version of its own.</param>
    /// <param name="Known">What is already kept of it.</param>
    private sealed record ReceivedVersion(SyncEnvelope Envelope, FinalizedPassdownSyncPayload Payload, bool IsOwnRecord, FinalizedVersionSummary? Known)
    {
        /// <summary>Whether storing it with this PDF state would add anything.</summary>
        public bool IsNews(FinalizedVersionPdfState state) =>
            !IsOwnRecord && (Known is null || (Known.PdfState != FinalizedVersionPdfState.Kept && Known.PdfState != state) || Known.PublishedByDeviceId is null);

        public FinalizedVersionToKeep ToKeep(FinalizedVersionPdfState state, byte[]? pdf, DateTimeOffset now) =>
            new(Payload.ToIdentity(), Envelope.PayloadSchemaVersion, Envelope.Payload.GetRawText(), Envelope.DeviceId, now, state, pdf);
    }

    /// <summary>The PDF the version declares; null, with the text kept, if the file is anything else.</summary>
    private async Task<byte[]?> ReadDeclaredPdfAsync(
        ReceivedVersion received, string pdfPath, FileInfo pdfInfo, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var payload = received.Payload;
        byte[] pdfBytes;
        try
        {
            // Phase 18A SEC-003: never buffer an arbitrarily large untrusted file into memory. A real
            // frozen passdown PDF is far below this bound (see SyncFileReader.MaxPdfFileBytes).
            if (payload.PdfSizeBytes > SyncFileReader.MaxPdfFileBytes || pdfInfo.Length > SyncFileReader.MaxPdfFileBytes)
            {
                await KeepTextAsync(received, FinalizedVersionPdfState.Unverified, now, counters, cancellationToken).ConfigureAwait(false);
                counters.Malformed++;
                return null;
            }

            pdfBytes = await File.ReadAllBytesAsync(pdfPath, cancellationToken).ConfigureAwait(false);
            counters.HistoryPdfBytesRead += pdfBytes.LongLength;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await KeepTextAsync(received, FinalizedVersionPdfState.Missing, now, counters, cancellationToken).ConfigureAwait(false);
            counters.IoFailures++;
            return null;
        }

        var actualPdfHash = Convert.ToHexStringLower(SHA256.HashData(pdfBytes));
        if (!string.Equals(actualPdfHash, payload.PdfSha256, StringComparison.OrdinalIgnoreCase) || pdfBytes.LongLength != payload.PdfSizeBytes)
        {
            // Corrupt/hash-mismatched PDF — never imported, and the local (if any) copy is never
            // touched (§17). Counted as a conflict: this needs a human to look at it, exactly like the
            // integrity conditions of the caller.
            await KeepTextAsync(received, FinalizedVersionPdfState.Unverified, now, counters, cancellationToken).ConfigureAwait(false);
            _validatedHistoryPdfs.Remove(pdfPath);
            counters.HistoryConflicts++;
            counters.Conflicts++;
            return null;
        }

        _validatedHistoryPdfs[pdfPath] = (pdfInfo.Length, pdfInfo.LastWriteTimeUtc);
        return pdfBytes;
    }

    /// <summary>Keeps the version without a PDF. A refusal of the database counts as a failure of this one file; the next pass tries again.</summary>
    private async Task KeepTextAsync(ReceivedVersion received, FinalizedVersionPdfState state, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        if (finalizedVersionRepository is null || !received.IsNews(state))
        {
            return;
        }

        try
        {
            await finalizedVersionRepository.KeepAsync(received.ToKeep(state, null, now), cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException ex)
        {
            counters.IoFailures++;
            counters.DatabaseErrorCode = ex.SqliteErrorCode;
        }
    }

    /// <summary>
    /// Stores the version with its PDF and what the sync notes about it, together. False if the database refused: nothing of it is stored then, the
    /// other files go on, and the next pass tries again. The version comes last, because the sync's part reads through a second connection and a
    /// large PDF can make SQLite lock the database before the end of the transaction.
    /// </summary>
    private async Task<bool> KeepWithAsync(
        ReceivedVersion received, byte[]? pdf, DateTimeOffset now, Counters counters, Func<IUnitOfWork?, Task> syncPart, CancellationToken cancellationToken)
    {
        try
        {
            if (finalizedVersionRepository is null || !received.IsNews(FinalizedVersionPdfState.Kept))
            {
                await syncPart(null).ConfigureAwait(false);
                return true;
            }

            await using var unitOfWork = await _versionUnitOfWork!.BeginAsync(cancellationToken).ConfigureAwait(false);
            await syncPart(unitOfWork).ConfigureAwait(false);
            await finalizedVersionRepository.KeepAsync(
                received.ToKeep(pdf is null ? FinalizedVersionPdfState.Missing : FinalizedVersionPdfState.Kept, pdf, now), unitOfWork, cancellationToken).ConfigureAwait(false);
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SqliteException ex)
        {
            counters.IoFailures++;
            counters.DatabaseErrorCode = ex.SqliteErrorCode;
            return false;
        }
    }

    // ----- History: export (Phase 16E §8/§9/§10) -----

    /// <summary>
    /// Walks every local finalized passdown (Phase 16E §10 bootstrap included — a never-synced record
    /// has no <see cref="SyncEntityState"/> row, so its hash trivially never matches
    /// <see cref="SyncEntityState.SyncedContentHash"/>) and exports any not already confirmed in sync.
    /// Since finalized passdowns are immutable, <see cref="FinalizedPassdown.ContentHash"/> for a given
    /// id never changes — a single equality check against <see cref="SyncEntityState.SyncedContentHash"/>
    /// is sufficient for both "never exported" and "already exported, nothing to do" (no revision
    /// bookkeeping needed the way drafts/notes need it). No tombstone export exists for History (Phase
    /// 16E §20 — there is no delete operation for finalized passdowns at all).
    /// </summary>
    private async Task ExportHistoryAsync(string root, Guid deviceId, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var metadata = await finalizedPassdownRepository.ListForSyncAsync(cancellationToken).ConfigureAwait(false);

        foreach (var item in metadata)
        {
            using var turn = await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false);

            var entityId = SyncEntityIdentity.ForFinalizedPassdown(item.Id);
            var state = await stateRepository.GetAsync(SyncEntityType.FinalizedPassdown, entityId, cancellationToken).ConfigureAwait(false);
            if (state is { ConflictState: SyncConflictState.Conflicting } && state.ConflictRemoteDeviceId != Guid.Empty)
            {
                // Never export over an unresolved immutable-history conflict (§13/§20). Without a computer's number the other version was
                // found in an earlier folder and not in this one, so this record may go here; the check of the files below still decides.
                continue;
            }

            if (state is not null && string.Equals(state.SyncedContentHash, item.ContentHash, StringComparison.Ordinal))
            {
                continue; // Already in sync — insert-only content never changes, so this alone is sufficient (§6/§21).
            }

            var record = await finalizedPassdownRepository.GetByDateAsync(item.PassdownDate, cancellationToken).ConfigureAwait(false);
            if (record is null || record.Id != item.Id || !record.HasFrozenPdf)
            {
                // Defensive: raced with something else since the metadata listing, or a legacy pre-9C
                // row with no frozen PDF at all — never regenerated (§4), so there is nothing to export.
                continue;
            }

            var payload = FinalizedPassdownSyncPayload.FromDomain(record);
            var envelope = HistoryFileProtection.CreateEnvelope(record, payload, deviceId);

            var jsonPath = SyncPathService.GetHistoryJsonFilePath(root, record.PassdownDate, record.Id);
            var pdfPath = SyncPathService.GetHistoryPdfFilePath(root, record.PassdownDate, record.Id);

            if (!await HistoryFileProtection.MayWriteAsync(jsonPath, pdfPath, payload, cancellationToken).ConfigureAwait(false))
            {
                // Another version, or one that can't be judged (its PDF missing, unreadable, newer format). It is never replaced.
                counters.HeldBackFiles.Add($"{Path.GetFileName(Path.GetDirectoryName(jsonPath))}/{Path.GetFileName(jsonPath)} (or its PDF)");
                continue;
            }

            try
            {
                // PDF first, JSON last (§8/§9/§24) — a reader must never observe a JSON envelope whose
                // PDF companion isn't already fully present; the presence of a valid JSON record means
                // its PDF is guaranteed complete.
                await AtomicFileWriter.WriteBytesAsync(pdfPath, record.PdfBytes!, cancellationToken).ConfigureAwait(false);
                await AtomicFileWriter.WriteTextAsync(jsonPath, SyncEnvelopeSerializer.Serialize(envelope), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                counters.IoFailures++;
                continue; // Left dirty (state unchanged) — retried next pass (§9/§34); OneDrive never part of the finalization transaction itself.
            }

            await stateRepository.UpsertAsync(
                (state ?? SyncEntityState.CreateNew(SyncEntityType.FinalizedPassdown, entityId, now)) with
                {
                    SyncedRevision = 1,
                    SyncedContentHash = record.ContentHash,
                    UpdatedAtUtc = now,
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            counters.HistoryExported++;
            counters.Exported++;
        }
    }

    // ----- Tombstone export (shared by drafts and notes) -----

    /// <summary>
    /// Exports a tombstone for every entity this device knows about (has a <see cref="SyncEntityState"/>
    /// row) but no longer has a domain row for (Phase 16D §13) — independent of whether that domain row
    /// still exists, since it may already be gone by the time this runs. Skips anything with a domain
    /// row (<paramref name="liveEntityIds"/>, handled by the normal content-export loop above), anything
    /// mid-conflict (never export over an unresolved conflict), and anything already recorded as
    /// synced-as-deleted (<see cref="SyncContentHash.TombstoneMarker"/> — idempotence, §21).
    /// </summary>
    private async Task ExportPendingTombstonesAsync(
        string root, Guid deviceId, DateTimeOffset now, IReadOnlySet<string> liveEntityIds, SyncEntityType entityType, Counters counters, CancellationToken cancellationToken)
    {
        var states = await stateRepository.ListByTypeAsync(entityType, cancellationToken).ConfigureAwait(false);

        foreach (var state in states)
        {
            using var turn = await _gateToFolder.EnterAsync(root, cancellationToken).ConfigureAwait(false);

            if (liveEntityIds.Contains(state.EntityId))
            {
                continue;
            }

            if (state.ConflictState == SyncConflictState.Conflicting)
            {
                continue;
            }

            if (string.Equals(state.SyncedContentHash, SyncContentHash.TombstoneMarker, StringComparison.Ordinal)
                && !counters.SendAgain.Contains(new SyncEntityKey(entityType, state.EntityId)))
            {
                continue; // Already synced as deleted — nothing to export (§21 idempotence).
            }

            // Never trust a two-way if/else here (a real bug this phase fixed): each mutable,
            // tombstone-capable entity type has its own filename shape and its own payload schema
            // version constant — a generalized switch is what keeps a third/fourth type (Phase 17B's
            // MonthlyErt/ErtDateOverride) from being silently misparsed as a Note.
            string targetPath;
            int payloadSchemaVersion;
            switch (entityType)
            {
                case SyncEntityType.AssociateDraft:
                    if (!SyncEntityIdentity.TryParseDraftId(state.EntityId, out var operatingDate))
                    {
                        continue; // Defensive: a malformed entity id can never have reached this table via normal code paths.
                    }

                    targetPath = SyncPathService.GetDraftFilePath(root, operatingDate);
                    payloadSchemaVersion = AssociateDraftPayload.CurrentSchemaVersion;
                    break;

                case SyncEntityType.OperationalNote:
                    if (!SyncEntityIdentity.TryParseNoteId(state.EntityId, out var noteId))
                    {
                        continue;
                    }

                    targetPath = SyncPathService.GetOperationalNoteFilePath(root, noteId);
                    payloadSchemaVersion = OperationalNoteSyncPayload.CurrentSchemaVersion;
                    break;

                case SyncEntityType.MonthlyErt:
                    if (!SyncEntityIdentity.TryParseMonthlyErtId(state.EntityId, out var year, out var month))
                    {
                        continue;
                    }

                    targetPath = SyncPathService.GetMonthlyErtFilePath(root, year, month);
                    payloadSchemaVersion = MonthlyErtSyncPayload.CurrentSchemaVersion;
                    break;

                case SyncEntityType.ErtDateOverride:
                    if (!SyncEntityIdentity.TryParseErtDateOverrideId(state.EntityId, out var overrideDate))
                    {
                        continue;
                    }

                    targetPath = SyncPathService.GetErtDateOverrideFilePath(root, overrideDate);
                    payloadSchemaVersion = ErtDateOverrideSyncPayload.CurrentSchemaVersion;
                    break;

                default:
                    // FinalizedPassdown has no tombstone model (§20) and is never passed to this method.
                    continue;
            }

            var envelope = new SyncEnvelope
            {
                SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                EntityType = entityType,
                EntityId = state.EntityId,
                DeviceId = deviceId,
                Revision = 0, // numbered when it is published
                ModifiedUtc = now,
                IsDeleted = true,
                PayloadSchemaVersion = payloadSchemaVersion,
                Payload = JsonSerializer.SerializeToElement<object?>(null),
            };

            // A deletion that could not go out stays local and pending (§13).
            await PublishAsync(targetPath, envelope, SyncContentHash.TombstoneMarker, state, now, counters, cancellationToken).ConfigureAwait(false);
        }
    }

    // ----- Shared by all four mutable record types (Phase 43S2) -----

    /// <summary>Publishes one record and records it as shared. Whatever was counted or decided on this computer meanwhile stays.</summary>
    private async Task PublishAsync(
        string path, SyncEnvelope envelope, string contentHash, SyncEntityState? state, DateTimeOffset now, Counters counters, CancellationToken cancellationToken)
    {
        var (outcome, published) = await SyncRecordPublisher.PublishAsync(path, envelope, state, reviewed: null, cancellationToken).ConfigureAwait(false);
        if (outcome == SyncPublishOutcome.HeldBack)
        {
            counters.HeldBackFiles.Add($"{Path.GetFileName(Path.GetDirectoryName(path))}/{Path.GetFileName(path)}"); // Still pending; the next pass takes the file in first.
            return;
        }

        if (outcome == SyncPublishOutcome.WriteFailed)
        {
            counters.IoFailures++; // Left dirty (state unchanged) — retried next pass (§7/§30).
            return;
        }

        await using var unitOfWork = unitOfWorkFactory is null ? null : await unitOfWorkFactory.BeginAsync(CancellationToken.None).ConfigureAwait(false);
        var current = await stateRepository.GetAsync(envelope.EntityType, envelope.EntityId, CancellationToken.None).ConfigureAwait(false)
            ?? SyncEntityState.CreateNew(envelope.EntityType, envelope.EntityId, now);
        await stateRepository.UpsertAsync(
            current with
            {
                LocalRevision = Math.Max(current.LocalRevision, published.Revision),
                SyncedRevision = published.Revision,
                SyncedContentHash = contentHash,
                UpdatedAtUtc = now,
            },
            unitOfWork, CancellationToken.None).ConfigureAwait(false);
        if (unitOfWork is not null)
        {
            await unitOfWork.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        counters.Exported++;
    }

    /// <summary>
    /// A file this computer has already taken in is in the folder. If this computer has published something newer since, the folder went back
    /// to an older file, and the newer version is sent again. If it is the very version held here, it was received, not published (RC.16 didn't record that).
    /// </summary>
    private async Task AfterKnownFileAsync(
        SyncEnvelope envelope, string remoteHash, SyncEntityState? state, Guid deviceId, DateTimeOffset now, IUnitOfWork? unitOfWork, Counters counters, CancellationToken cancellationToken)
    {
        counters.Unchanged++;
        if (state is not { ConflictState: SyncConflictState.None })
        {
            return;
        }

        var isWhatWasShared = string.Equals(state.SyncedContentHash, envelope.IsDeleted ? SyncContentHash.TombstoneMarker : remoteHash, StringComparison.Ordinal);
        if (envelope.DeviceId == deviceId && !(state.LastRemoteDeviceId == deviceId && SyncVersions.IsSharedVersionUnderUnknownNumber(envelope, remoteHash, state)))
        {
            // The second case: this computer's own file has other content than the version taken over since. RC.17 left that behind when "Keep
            // This Device" was sent but not recorded and the other version was chosen afterwards; both computers then said they agree.
            if (envelope.Revision < state.SyncedRevision || !isWhatWasShared)
            {
                counters.SendAgain.Add(new SyncEntityKey(state.EntityType, state.EntityId));
            }

            return;
        }

        if (SyncVersions.IsSharedVersionUnderUnknownNumber(envelope, remoteHash, state))
        {
            // Recognised by its content; from here on its number counts again, and an unsent change can replace the file.
            await stateRepository.UpsertAsync(
                state with { LastRemoteDeviceId = envelope.DeviceId, LastRemoteRevision = envelope.Revision, UpdatedAtUtc = now }, unitOfWork, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (state.SyncedRevision == 0)
        {
            return;
        }

        if (!isWhatWasShared)
        {
            counters.SendAgain.Add(new SyncEntityKey(state.EntityType, state.EntityId));
        }
        else if (state.LastRemoteRevision == envelope.Revision)
        {
            await stateRepository.UpsertAsync(
                SyncVersions.Received(state, state.EntityType, state.EntityId, envelope.DeviceId, envelope.Revision, state.SyncedContentHash, now),
                unitOfWork, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Both devices agree. An unresolved conflict recorded for this entity is cleared only when it is moot — the same remote device has
    /// since moved to agreeing content, or the recorded content itself means the same as local (Phase 31B, e.g. one detected before
    /// order-independent comparison). A conflict with a different device's still-different content is preserved untouched.
    /// </summary>
    private async Task RecordAgreementAsync(
        SyncEntityType entityType, string entityId, SyncEnvelope envelope, string agreedHash, Func<SyncConflictRecord, bool> recordedConflictMeansTheSame,
        SyncEntityState? state, DateTimeOffset now, IUnitOfWork? unitOfWork, CancellationToken cancellationToken)
    {
        var conflict = await conflictRepository.GetAsync(entityType, entityId, cancellationToken).ConfigureAwait(false);
        var agreed = SyncVersions.Received(state, entityType, entityId, envelope.DeviceId, envelope.Revision, agreedHash, now);
        if (conflict is not null && conflict.RemoteDeviceId != envelope.DeviceId && conflict.RemoteContentHash != agreedHash && !recordedConflictMeansTheSame(conflict))
        {
            agreed = agreed with
            {
                ConflictState = state?.ConflictState ?? SyncConflictState.None,
                ConflictRemoteDeviceId = state?.ConflictRemoteDeviceId,
                ConflictRemoteRevision = state?.ConflictRemoteRevision,
                ConflictRemoteContentHash = state?.ConflictRemoteContentHash,
                ConflictDetectedAtUtc = state?.ConflictDetectedAtUtc,
            };
        }
        else if (conflict is not null)
        {
            await conflictRepository.DeleteAsync(entityType, entityId, unitOfWork, cancellationToken).ConfigureAwait(false);
        }

        await stateRepository.UpsertAsync(agreed, unitOfWork, cancellationToken).ConfigureAwait(false);
    }

    // ----- Conflict persistence (shared by drafts and notes, Phase 16D §2/§10) -----

    /// <summary>Phase 31B: whether a recorded (non-deletion) ERT conflict's remote content means the same as the local content.</summary>
    private static bool IsSemanticallySameAsLocal(SyncConflictRecord conflict, string? localSemanticHash, Func<string, string> semanticHashOf)
    {
        if (localSemanticHash is null || conflict.RemoteIsDeleted || conflict.RemotePayloadJson is null)
        {
            return false;
        }

        try
        {
            return string.Equals(semanticHashOf(conflict.RemotePayloadJson), localSemanticHash, StringComparison.Ordinal);
        }
        catch (Exception ex) when (SyncPayloadValidator.IsPayloadDecodeFailure(ex) || ex is InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Persists a newly-detected conflict's full remote envelope (so 16D resolution can act on it after
    /// a restart, §2), or — if this entity is already known to be conflicting — leaves the originally
    /// stored conflict untouched and only records that newer remote activity exists (§10: never
    /// silently replace an unresolved conflict's stored payload).
    /// </summary>
    private async Task RecordConflictAsync(
        SyncEntityType entityType, string entityId, SyncEnvelope envelope,
        string? remotePayloadJson, string? remoteHash, bool isDeleted,
        SyncEntityState? state, DateTimeOffset now, IUnitOfWork? unitOfWork, CancellationToken cancellationToken)
    {
        var existingConflict = await conflictRepository.GetAsync(entityType, entityId, cancellationToken).ConfigureAwait(false);

        if (existingConflict is null)
        {
            var conflict = new SyncConflictRecord(
                entityType, entityId, envelope.DeviceId, envelope.Revision, envelope.ModifiedUtc, isDeleted,
                isDeleted ? null : envelope.PayloadSchemaVersion,
                remotePayloadJson, remoteHash, now, null, null, null);
            await conflictRepository.UpsertAsync(conflict, unitOfWork, cancellationToken).ConfigureAwait(false);
            await stateRepository.UpsertAsync(Conflicting(state, conflict, now), unitOfWork, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (existingConflict.RemoteDeviceId == envelope.DeviceId && existingConflict.RemoteRevision == envelope.Revision)
        {
            // The exact same remote revision we already recorded — consistent re-detection, not new activity.
            return;
        }

        if (existingConflict.RemoteDeviceId == Guid.Empty && existingConflict.RemoteIsDeleted == isDeleted
            && (isDeleted || string.Equals(existingConflict.RemoteContentHash, remoteHash, StringComparison.Ordinal)))
        {
            // The waiting version itself, now with the number it has in this folder.
            var identified = existingConflict with { RemoteDeviceId = envelope.DeviceId, RemoteRevision = envelope.Revision };
            await conflictRepository.UpsertAsync(identified, unitOfWork, cancellationToken).ConfigureAwait(false);
            await stateRepository.UpsertAsync(Conflicting(state, identified, now), unitOfWork, cancellationToken).ConfigureAwait(false);
            return;
        }

        await conflictRepository.UpsertAsync(
            existingConflict with
            {
                NewerRemoteDeviceId = envelope.DeviceId,
                NewerRemoteRevision = envelope.Revision,
                NewerRemoteDetectedAtUtc = now,
            },
            unitOfWork, cancellationToken).ConfigureAwait(false);
    }

    private sealed class Counters
    {
        /// <summary><see cref="SyncConfiguration.OwnFilesMayBeDeleted"/> for this pass.</summary>
        public bool OwnFilesMayBeDeleted;

        /// <summary>A record deleted here while another folder was in use doesn't come back unasked from this computer's own old file.</summary>
        public SyncImportDecision OwnWhereDeleted(SyncEnvelope envelope, Guid deviceId, SyncImportDecision decision) =>
            OwnFilesMayBeDeleted && envelope.DeviceId == deviceId && decision == SyncImportDecision.RemoteOnlyImport ? SyncImportDecision.LocalDeletionConflict : decision;

        public int Imported;
        public int Exported;
        public int Unchanged;
        public int Conflicts;
        public int Malformed;
        public int IoFailures;
        public int? DatabaseErrorCode;

        /// <summary>Phase 43S2: records not published because the file in the folder can't be read, or arrived a moment ago.</summary>
        public List<string> HeldBackFiles { get; } = [];
        public int HistoryImported;
        public int HistoryRecovered;

        /// <summary>What the pass saw in the history folder; null if there was none.</summary>
        public string[]? HistoryFileNames;
        public int HistoryExported;
        public int HistoryUnchanged;
        public int HistoryConflicts;
        public int HistoryIncomplete;
        public long HistoryPdfBytesRead;
        public int HistoryPdfRevalidationsSkipped;
        public OfficialPriceHistorySyncResult? PriceHistory;

        /// <summary>Phase 18B REL-004: local entities this pass changed (imported, updated, or deleted) — published to open editors once the pass ends.</summary>
        public List<SyncEntityKey> ChangedLocally { get; } = [];

        /// <summary>Phase 43S2: records this computer has already published although the folder shows an older version.</summary>
        public HashSet<SyncEntityKey> SendAgain { get; } = [];

        public PersonalSyncResult ToResult() => new(
            PersonalSyncOutcome.Completed, Imported, Exported, Unchanged, Conflicts, Malformed, IoFailures, null,
            HistoryImported, HistoryExported, HistoryUnchanged, HistoryConflicts, HistoryIncomplete,
            PriceHistory?.ObservationsMerged ?? 0, (PriceHistory?.ObservationsRejected ?? 0) + (PriceHistory?.IntegrityConflicts ?? 0),
            IncludesOfficialPriceHistory: PriceHistory is not null) { HeldBackFiles = HeldBackFiles, DatabaseErrorCode = DatabaseErrorCode, HistoryRecoveredCount = HistoryRecovered };
    }
}
