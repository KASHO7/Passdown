using System.Globalization;
using System.Text.Json;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>
/// <see cref="IPersonalSyncConflictResolutionService"/> — every step of Phase 16D conflict review and
/// explicit resolution (§19): validation, persistence, revision/rebase changes, export, and conflict
/// clearing. No ViewModel contains any of this logic (§19); a ViewModel only calls this service and
/// renders what it returns.
/// </summary>
public sealed class PersonalSyncConflictResolutionService(
    IPersonalSyncSettingsService settingsService,
    IDeviceIdProvider deviceIdProvider,
    IAssociateDraftRepository draftRepository,
    IOperationalNoteRepository noteRepository,
    ISyncEntityStateRepository stateRepository,
    ISyncConflictRepository conflictRepository,
    IUnitOfWorkFactory unitOfWorkFactory,
    IClock clock,
    IMonthlyErtRepository monthlyErtRepository,
    IErtDateOverrideRepository ertDateOverrideRepository,
    ISyncLocalChangeNotifier? changeNotifier = null,
    SyncTransferGate? transferGate = null) : IPersonalSyncConflictResolutionService
{
    private static readonly JsonSerializerOptions DraftPayloadWriteOptions = new();

    /// <summary>
    /// Phase 16E §13/§30: "Keep This Device"/"Use Other Device"/"Accept Deletion" all assume a mutable
    /// entity that can be safely rewritten — none of that applies to an already-finalized, immutable
    /// History record. Refusing explicitly here (rather than falling into the draft/note branching
    /// below, which would misinterpret a finalized-passdown Guid as a note id) is defense-in-depth: no
    /// UI in this release calls these methods with <see cref="SyncEntityType.FinalizedPassdown"/> (that
    /// entity type is excluded from <see cref="GetConflictsAsync"/>'s list), but a future caller must
    /// never be able to mutate finalized History through this seam.
    /// </summary>
    private static readonly ConflictResolutionResult FinalizedPassdownResolutionRefused = ConflictResolutionResult.WrongActionForConflict(
        "Finalized History conflicts cannot be resolved automatically in this release — this requires manual/admin review.");

    /// <summary>
    /// The mutable-entity (draft/note) conflict review list (Phase 16D §3/§4). Deliberately excludes
    /// <see cref="SyncEntityType.FinalizedPassdown"/> conflicts (Phase 16E §13/§14/§30): this service's
    /// draft-vs-note branching below has no third case, and immutable-history conflicts have no "Keep
    /// This Device"/"Use Other Device" resolution in this release (spec §13/§30 explicitly forbid
    /// offering those against an already-finalized record) — surfacing one here with no safe action to
    /// take on it would be actively misleading. History conflict visibility in 16E is the
    /// <see cref="PersonalSyncResult.HistoryConflictCount"/> line in the Sync Now result only; a
    /// dedicated admin-facing review surface is deferred beyond 16E.
    /// </summary>
    public async Task<IReadOnlyList<SyncConflictSummary>> GetConflictsAsync(CancellationToken cancellationToken = default)
    {
        var records = await conflictRepository.ListAsync(cancellationToken).ConfigureAwait(false);
        var summaries = new List<SyncConflictSummary>(records.Count);

        foreach (var record in records)
        {
            if (record.EntityType == SyncEntityType.FinalizedPassdown)
            {
                continue;
            }

            summaries.Add(await BuildSummaryAsync(record, cancellationToken).ConfigureAwait(false));
        }

        return summaries;
    }

    private async Task<SyncConflictSummary> BuildSummaryAsync(SyncConflictRecord record, CancellationToken cancellationToken)
    {
        bool isLocalDeletion;
        string displayLabel;

        switch (record.EntityType)
        {
            case SyncEntityType.AssociateDraft:
            {
                SyncEntityIdentity.TryParseDraftId(record.EntityId, out var operatingDate);
                var local = await draftRepository.GetAsync(operatingDate, cancellationToken).ConfigureAwait(false);
                isLocalDeletion = local is null;
                displayLabel = $"{operatingDate.ToString("MMM d", PresentationCulture.UnitedStates)} Draft";
                break;
            }

            case SyncEntityType.MonthlyErt:
            {
                SyncEntityIdentity.TryParseMonthlyErtId(record.EntityId, out var year, out var month);
                var local = await monthlyErtRepository.GetAsync(year, month, cancellationToken).ConfigureAwait(false);
                isLocalDeletion = local is null;
                displayLabel = $"{new DateOnly(year, month, 1).ToString("MMMM yyyy", PresentationCulture.UnitedStates)} Early Ride Time";
                break;
            }

            case SyncEntityType.ErtDateOverride:
            {
                SyncEntityIdentity.TryParseErtDateOverrideId(record.EntityId, out var operatingDate);
                var local = await ertDateOverrideRepository.GetAsync(operatingDate, cancellationToken).ConfigureAwait(false);
                isLocalDeletion = local is null;
                displayLabel = $"{operatingDate.ToString("MMM d, yyyy", PresentationCulture.UnitedStates)} Early Ride Time override";
                break;
            }

            default: // OperationalNote — every other entity type is excluded from GetConflictsAsync's list.
            {
                SyncEntityIdentity.TryParseNoteId(record.EntityId, out var noteId);
                var local = await noteRepository.GetByIdAsync(noteId, cancellationToken).ConfigureAwait(false);
                isLocalDeletion = local is null;
                var title = local?.Title ?? (record is { RemoteIsDeleted: false, RemotePayloadJson: not null }
                    ? OperationalNoteSyncPayloadSerializer.Deserialize(record.RemotePayloadJson).Title
                    : "Operational Note");
                displayLabel = $"Operational Note: \"{title}\"";
                break;
            }
        }

        return new SyncConflictSummary(
            record.EntityType,
            record.EntityId,
            displayLabel,
            record.RemoteIsDeleted,
            isLocalDeletion,
            record.RemoteDeviceId,
            record.RemoteRevision,
            record.RemoteModifiedUtc,
            record.DetectedAtUtc,
            record.NewerRemoteDeviceId is not null) { IsFromThisComputer = record.RemoteDeviceId == deviceIdProvider.GetOrCreateDeviceId() };
    }

    public async Task<DraftConflictDetail?> GetDraftConflictDetailAsync(DateOnly operatingDate, CancellationToken cancellationToken = default)
    {
        var entityId = SyncEntityIdentity.ForDraft(operatingDate);
        var record = await conflictRepository.GetAsync(SyncEntityType.AssociateDraft, entityId, cancellationToken).ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        var local = await draftRepository.GetAsync(operatingDate, cancellationToken).ConfigureAwait(false);
        var localPayload = local is null ? null : AssociateDraftPayloadSerializer.Deserialize(local.PayloadJson);
        var remotePayload = record is { RemoteIsDeleted: false, RemotePayloadJson: not null }
            ? AssociateDraftPayloadSerializer.Deserialize(record.RemotePayloadJson)
            : null;

        return new DraftConflictDetail(
            operatingDate,
            localPayload,
            remotePayload,
            record.RemoteIsDeleted,
            local is null,
            record.RemoteDeviceId,
            record.RemoteModifiedUtc,
            record.NewerRemoteDeviceId is not null);
    }

    public async Task<NoteConflictDetail?> GetNoteConflictDetailAsync(Guid noteId, CancellationToken cancellationToken = default)
    {
        var entityId = SyncEntityIdentity.ForNote(noteId);
        var record = await conflictRepository.GetAsync(SyncEntityType.OperationalNote, entityId, cancellationToken).ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        var local = await noteRepository.GetByIdAsync(noteId, cancellationToken).ConfigureAwait(false);
        var remotePayload = record is { RemoteIsDeleted: false, RemotePayloadJson: not null }
            ? OperationalNoteSyncPayloadSerializer.Deserialize(record.RemotePayloadJson)
            : null;

        return new NoteConflictDetail(
            noteId,
            local,
            remotePayload,
            record.RemoteIsDeleted,
            local is null,
            record.RemoteDeviceId,
            record.RemoteModifiedUtc,
            record.NewerRemoteDeviceId is not null);
    }

    public async Task<ConflictResolutionResult> ResolveKeepLocalAsync(SyncEntityType entityType, string entityId, CancellationToken cancellationToken = default)
    {
        if (entityType == SyncEntityType.FinalizedPassdown)
        {
            return FinalizedPassdownResolutionRefused;
        }

        var conflict = await conflictRepository.GetAsync(entityType, entityId, cancellationToken).ConfigureAwait(false);
        if (conflict is null)
        {
            return ConflictResolutionResult.NoConflictFound();
        }

        var snapshot = await settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot.Status != PersonalSyncStatus.Ready)
        {
            return ConflictResolutionResult.ExportUnavailable();
        }

        if (snapshot.IsOtherFolderThanLastSynced)
        {
            return ConflictResolutionResult.SyncFirst();
        }

        var root = snapshot.SyncRootPath!;
        var deviceId = deviceIdProvider.GetOrCreateDeviceId();
        var now = clock.UtcNow;

        if (entityType == SyncEntityType.AssociateDraft)
        {
            SyncEntityIdentity.TryParseDraftId(entityId, out var operatingDate);
            var local = await draftRepository.GetAsync(operatingDate, cancellationToken).ConfigureAwait(false);

            SyncEnvelope envelope;
            string newHash;
            if (local is not null)
            {
                var payload = AssociateDraftPayloadSerializer.Deserialize(local.PayloadJson);
                newHash = SyncContentHash.ComputeDraftHash(payload);
                envelope = new SyncEnvelope
                {
                    SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                    EntityType = entityType,
                    EntityId = entityId,
                    DeviceId = deviceId,
                    Revision = 0, // numbered when it is published
                    ModifiedUtc = now,
                    IsDeleted = false,
                    PayloadSchemaVersion = local.SchemaVersion,
                    Payload = JsonSerializer.SerializeToElement(payload, DraftPayloadWriteOptions),
                };
            }
            else
            {
                newHash = SyncContentHash.TombstoneMarker;
                envelope = new SyncEnvelope
                {
                    SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                    EntityType = entityType,
                    EntityId = entityId,
                    DeviceId = deviceId,
                    Revision = 0, // numbered when it is published
                    ModifiedUtc = now,
                    IsDeleted = true,
                    PayloadSchemaVersion = AssociateDraftPayload.CurrentSchemaVersion,
                    Payload = JsonSerializer.SerializeToElement<object?>(null),
                };
            }

            return await PublishDecisionAsync(root, SyncPathService.GetDraftFilePath(root, operatingDate), envelope, newHash, conflict, saveLocal: null, now, cancellationToken).ConfigureAwait(false);
        }
        else if (entityType == SyncEntityType.OperationalNote)
        {
            SyncEntityIdentity.TryParseNoteId(entityId, out var noteId);
            var local = await noteRepository.GetByIdAsync(noteId, cancellationToken).ConfigureAwait(false);

            SyncEnvelope envelope;
            string newHash;
            if (local is not null)
            {
                var payload = OperationalNoteSyncPayload.FromDomain(local);
                newHash = SyncContentHash.ComputeNoteHash(payload);
                envelope = new SyncEnvelope
                {
                    SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                    EntityType = entityType,
                    EntityId = entityId,
                    DeviceId = deviceId,
                    Revision = 0, // numbered when it is published
                    ModifiedUtc = now,
                    IsDeleted = false,
                    PayloadSchemaVersion = OperationalNoteSyncPayload.CurrentSchemaVersion,
                    Payload = JsonSerializer.SerializeToElement(payload, OperationalNoteSyncPayloadSerializer.Options),
                };
            }
            else
            {
                newHash = SyncContentHash.TombstoneMarker;
                envelope = new SyncEnvelope
                {
                    SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                    EntityType = entityType,
                    EntityId = entityId,
                    DeviceId = deviceId,
                    Revision = 0, // numbered when it is published
                    ModifiedUtc = now,
                    IsDeleted = true,
                    PayloadSchemaVersion = OperationalNoteSyncPayload.CurrentSchemaVersion,
                    Payload = JsonSerializer.SerializeToElement<object?>(null),
                };
            }

            return await PublishDecisionAsync(root, SyncPathService.GetOperationalNoteFilePath(root, noteId), envelope, newHash, conflict, saveLocal: null, now, cancellationToken).ConfigureAwait(false);
        }
        else if (entityType == SyncEntityType.MonthlyErt)
        {
            SyncEntityIdentity.TryParseMonthlyErtId(entityId, out var year, out var month);
            var local = await monthlyErtRepository.GetAsync(year, month, cancellationToken).ConfigureAwait(false);

            SyncEnvelope envelope;
            string newHash;
            if (local is not null)
            {
                var payload = MonthlyErtSyncPayload.FromDomain(local);
                newHash = SyncContentHash.ComputeMonthlyErtHash(payload);
                envelope = new SyncEnvelope
                {
                    SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                    EntityType = entityType,
                    EntityId = entityId,
                    DeviceId = deviceId,
                    Revision = 0, // numbered when it is published
                    ModifiedUtc = now,
                    IsDeleted = false,
                    PayloadSchemaVersion = MonthlyErtSyncPayload.CurrentSchemaVersion,
                    Payload = JsonSerializer.SerializeToElement(payload, MonthlyErtSyncPayloadSerializer.Options),
                };
            }
            else
            {
                newHash = SyncContentHash.TombstoneMarker;
                envelope = new SyncEnvelope
                {
                    SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                    EntityType = entityType,
                    EntityId = entityId,
                    DeviceId = deviceId,
                    Revision = 0, // numbered when it is published
                    ModifiedUtc = now,
                    IsDeleted = true,
                    PayloadSchemaVersion = MonthlyErtSyncPayload.CurrentSchemaVersion,
                    Payload = JsonSerializer.SerializeToElement<object?>(null),
                };
            }

            return await PublishDecisionAsync(root, SyncPathService.GetMonthlyErtFilePath(root, year, month), envelope, newHash, conflict, saveLocal: null, now, cancellationToken).ConfigureAwait(false);
        }
        else // ErtDateOverride
        {
            SyncEntityIdentity.TryParseErtDateOverrideId(entityId, out var operatingDate);
            var local = await ertDateOverrideRepository.GetAsync(operatingDate, cancellationToken).ConfigureAwait(false);

            SyncEnvelope envelope;
            string newHash;
            if (local is not null)
            {
                var payload = ErtDateOverrideSyncPayload.FromDomain(local);
                newHash = SyncContentHash.ComputeErtDateOverrideHash(payload);
                envelope = new SyncEnvelope
                {
                    SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                    EntityType = entityType,
                    EntityId = entityId,
                    DeviceId = deviceId,
                    Revision = 0, // numbered when it is published
                    ModifiedUtc = now,
                    IsDeleted = false,
                    PayloadSchemaVersion = ErtDateOverrideSyncPayload.CurrentSchemaVersion,
                    Payload = JsonSerializer.SerializeToElement(payload, ErtDateOverrideSyncPayloadSerializer.Options),
                };
            }
            else
            {
                newHash = SyncContentHash.TombstoneMarker;
                envelope = new SyncEnvelope
                {
                    SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
                    EntityType = entityType,
                    EntityId = entityId,
                    DeviceId = deviceId,
                    Revision = 0, // numbered when it is published
                    ModifiedUtc = now,
                    IsDeleted = true,
                    PayloadSchemaVersion = ErtDateOverrideSyncPayload.CurrentSchemaVersion,
                    Payload = JsonSerializer.SerializeToElement<object?>(null),
                };
            }

            return await PublishDecisionAsync(root, SyncPathService.GetErtDateOverrideFilePath(root, operatingDate), envelope, newHash, conflict, saveLocal: null, now, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<ConflictResolutionResult> ResolveUseRemoteAsync(SyncEntityType entityType, string entityId, CancellationToken cancellationToken = default)
    {
        if (entityType == SyncEntityType.FinalizedPassdown)
        {
            return FinalizedPassdownResolutionRefused;
        }

        var conflict = await conflictRepository.GetAsync(entityType, entityId, cancellationToken).ConfigureAwait(false);
        if (conflict is null)
        {
            return ConflictResolutionResult.NoConflictFound();
        }

        if (conflict.RemoteIsDeleted)
        {
            return ConflictResolutionResult.WrongActionForConflict(
                "The other device deleted this item — use Accept Deletion instead of Use Other Device.");
        }

        var now = clock.UtcNow;
        var rejected = await RejectedFileAsync(conflict, cancellationToken).ConfigureAwait(false);
        await using var unitOfWork = await unitOfWorkFactory.BeginAsync(cancellationToken).ConfigureAwait(false);
        if (!await IsStillWaitingAsync(conflict, cancellationToken).ConfigureAwait(false))
        {
            return ConflictResolutionResult.NoConflictFound(); // decided in the meantime
        }

        var state = await stateRepository.GetAsync(entityType, entityId, cancellationToken).ConfigureAwait(false);

        if (entityType == SyncEntityType.AssociateDraft)
        {
            SyncEntityIdentity.TryParseDraftId(entityId, out var operatingDate);
            await draftRepository.SaveAsync(
                new AssociateDraft(operatingDate, conflict.RemotePayloadSchemaVersion ?? AssociateDraftPayload.CurrentSchemaVersion, conflict.RemotePayloadJson!, conflict.RemoteModifiedUtc),
                unitOfWork, cancellationToken).ConfigureAwait(false);
        }
        else if (entityType == SyncEntityType.OperationalNote)
        {
            SyncEntityIdentity.TryParseNoteId(entityId, out var noteId);
            var remotePayload = OperationalNoteSyncPayloadSerializer.Deserialize(conflict.RemotePayloadJson!);
            var localExists = await noteRepository.GetByIdAsync(noteId, cancellationToken).ConfigureAwait(false) is not null;
            if (localExists)
            {
                await noteRepository.UpdateAsync(remotePayload.ToDomain(), unitOfWork, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await noteRepository.AddAsync(remotePayload.ToDomain(), unitOfWork, cancellationToken).ConfigureAwait(false);
            }
        }
        else if (entityType == SyncEntityType.MonthlyErt)
        {
            var remotePayload = MonthlyErtSyncPayloadSerializer.Deserialize(conflict.RemotePayloadJson!);
            await monthlyErtRepository.UpsertAsync(remotePayload.ToDomain(), unitOfWork, cancellationToken).ConfigureAwait(false);
        }
        else // ErtDateOverride
        {
            var remotePayload = ErtDateOverrideSyncPayloadSerializer.Deserialize(conflict.RemotePayloadJson!);
            await ertDateOverrideRepository.UpsertAsync(remotePayload.ToDomain(), unitOfWork, cancellationToken).ConfigureAwait(false);
        }

        await stateRepository.UpsertAsync(
            TakenOver(state, conflict, conflict.RemoteContentHash, rejected, now),
            unitOfWork, cancellationToken).ConfigureAwait(false);
        await conflictRepository.DeleteAsync(entityType, entityId, unitOfWork, cancellationToken).ConfigureAwait(false);
        await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);

        // Phase 18B REL-004: local data now holds the other device's version (or is deleted) — let a
        // clean open editor reload it; a dirty one stays protected by its own conditional save.
        changeNotifier?.Publish([new SyncEntityKey(entityType, entityId)]);

        return ConflictResolutionResult.Resolved();
    }

    public async Task<ConflictResolutionResult> ResolveAcceptDeletionAsync(SyncEntityType entityType, string entityId, CancellationToken cancellationToken = default)
    {
        if (entityType == SyncEntityType.FinalizedPassdown)
        {
            return FinalizedPassdownResolutionRefused;
        }

        var conflict = await conflictRepository.GetAsync(entityType, entityId, cancellationToken).ConfigureAwait(false);
        if (conflict is null)
        {
            return ConflictResolutionResult.NoConflictFound();
        }

        if (!conflict.RemoteIsDeleted)
        {
            return ConflictResolutionResult.WrongActionForConflict(
                "The other device did not delete this item — use Use Other Device instead of Accept Deletion.");
        }

        var now = clock.UtcNow;
        var rejected = await RejectedFileAsync(conflict, cancellationToken).ConfigureAwait(false);
        await using var unitOfWork = await unitOfWorkFactory.BeginAsync(cancellationToken).ConfigureAwait(false);
        if (!await IsStillWaitingAsync(conflict, cancellationToken).ConfigureAwait(false))
        {
            return ConflictResolutionResult.NoConflictFound(); // decided in the meantime
        }

        var state = await stateRepository.GetAsync(entityType, entityId, cancellationToken).ConfigureAwait(false);

        if (entityType == SyncEntityType.AssociateDraft)
        {
            SyncEntityIdentity.TryParseDraftId(entityId, out var operatingDate);
            await draftRepository.DeleteAsync(operatingDate, unitOfWork, cancellationToken).ConfigureAwait(false);
        }
        else if (entityType == SyncEntityType.OperationalNote)
        {
            SyncEntityIdentity.TryParseNoteId(entityId, out var noteId);
            await noteRepository.DeleteAsync(noteId, unitOfWork, cancellationToken).ConfigureAwait(false);
        }
        else if (entityType == SyncEntityType.MonthlyErt)
        {
            SyncEntityIdentity.TryParseMonthlyErtId(entityId, out var year, out var month);
            await monthlyErtRepository.DeleteAsync(year, month, unitOfWork, cancellationToken).ConfigureAwait(false);
        }
        else // ErtDateOverride
        {
            SyncEntityIdentity.TryParseErtDateOverrideId(entityId, out var operatingDate);
            await ertDateOverrideRepository.DeleteAsync(operatingDate, unitOfWork, cancellationToken).ConfigureAwait(false);
        }

        await stateRepository.UpsertAsync(
            TakenOver(state, conflict, SyncContentHash.TombstoneMarker, rejected, now),
            unitOfWork, cancellationToken).ConfigureAwait(false);
        await conflictRepository.DeleteAsync(entityType, entityId, unitOfWork, cancellationToken).ConfigureAwait(false);
        await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);

        // Phase 18B REL-004: local data now holds the other device's version (or is deleted) — let a
        // clean open editor reload it; a dirty one stays protected by its own conditional save.
        changeNotifier?.Publish([new SyncEntityKey(entityType, entityId)]);

        return ConflictResolutionResult.Resolved();
    }

    /// <inheritdoc />
    public async Task<ErtConflictDetail?> GetErtConflictDetailAsync(SyncEntityType entityType, string entityId, CancellationToken cancellationToken = default)
    {
        if (entityType is not (SyncEntityType.MonthlyErt or SyncEntityType.ErtDateOverride))
        {
            return null;
        }

        var conflict = await conflictRepository.GetAsync(entityType, entityId, cancellationToken).ConfigureAwait(false);
        if (conflict is null)
        {
            return null;
        }

        var (local, remote) = await LoadErtSidesAsync(conflict, cancellationToken).ConfigureAwait(false);
        return new ErtConflictDetail(
            entityType,
            entityId,
            local,
            remote,
            conflict.RemoteIsDeleted,
            local is null,
            conflict.RemoteDeviceId,
            conflict.RemoteModifiedUtc,
            conflict.NewerRemoteDeviceId is not null);
    }

    /// <inheritdoc />
    public async Task<ConflictResolutionResult> ResolveWithEditedErtRidesAsync(
        SyncEntityType entityType, string entityId, ErtConflictEditedResolution resolution, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (entityType is not (SyncEntityType.MonthlyErt or SyncEntityType.ErtDateOverride))
        {
            return ConflictResolutionResult.WrongActionForConflict("Only Early Ride Time conflicts can be edited.");
        }

        var conflict = await conflictRepository.GetAsync(entityType, entityId, cancellationToken).ConfigureAwait(false);
        if (conflict is null)
        {
            return ConflictResolutionResult.NoConflictFound();
        }

        var (local, remote) = await LoadErtSidesAsync(conflict, cancellationToken).ConfigureAwait(false);
        var baseSide = resolution.BaseSide == ErtResolutionBase.ThisDevice ? local : remote;
        if (baseSide is null)
        {
            return ConflictResolutionResult.WrongActionForConflict(resolution.BaseSide == ErtResolutionBase.ThisDevice
                ? "This device no longer has this Early Ride Time; choose the other device's settings as the base."
                : "The other device deleted this Early Ride Time; choose this device's settings as the base.");
        }

        var rides = Domain.Ert.ErtRideSelection.Distinct(resolution.Rides);
        if (baseSide.State == Domain.Ert.ErtConfigurationState.NoErt && rides.Count > 0)
        {
            return ConflictResolutionResult.WrongActionForConflict(
                "The chosen side has no Early Ride Time scheduled, so rides can't be added. Choose the side with Early Ride Time scheduled as the base.");
        }

        var snapshot = await settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot.Status != PersonalSyncStatus.Ready)
        {
            return ConflictResolutionResult.ExportUnavailable();
        }

        if (snapshot.IsOtherFolderThanLastSynced)
        {
            return ConflictResolutionResult.SyncFirst();
        }

        var root = snapshot.SyncRootPath!;
        var deviceId = deviceIdProvider.GetOrCreateDeviceId();
        var now = clock.UtcNow;

        string newHash;
        SyncEnvelope envelope;
        string path;
        Func<IUnitOfWork, Task> saveLocal;
        if (entityType == SyncEntityType.MonthlyErt)
        {
            SyncEntityIdentity.TryParseMonthlyErtId(entityId, out var year, out var month);
            var configuration = new MonthlyErtConfiguration(year, month, baseSide.State, baseSide.StartTime, rides, baseSide.Note, now);
            var payload = MonthlyErtSyncPayload.FromDomain(configuration);
            newHash = SyncContentHash.ComputeMonthlyErtHash(payload);
            envelope = ErtEnvelope(entityType, entityId, deviceId, now, MonthlyErtSyncPayload.CurrentSchemaVersion,
                JsonSerializer.SerializeToElement(payload, MonthlyErtSyncPayloadSerializer.Options));
            path = SyncPathService.GetMonthlyErtFilePath(root, year, month);
            saveLocal = unitOfWork => monthlyErtRepository.UpsertAsync(configuration, unitOfWork, cancellationToken);
        }
        else
        {
            SyncEntityIdentity.TryParseErtDateOverrideId(entityId, out var operatingDate);
            var dateOverride = new ErtDateOverride(operatingDate, baseSide.State, baseSide.StartTime, rides, baseSide.Note, now);
            var payload = ErtDateOverrideSyncPayload.FromDomain(dateOverride);
            newHash = SyncContentHash.ComputeErtDateOverrideHash(payload);
            envelope = ErtEnvelope(entityType, entityId, deviceId, now, ErtDateOverrideSyncPayload.CurrentSchemaVersion,
                JsonSerializer.SerializeToElement(payload, ErtDateOverrideSyncPayloadSerializer.Options));
            path = SyncPathService.GetErtDateOverrideFilePath(root, operatingDate);
            saveLocal = unitOfWork => ertDateOverrideRepository.UpsertAsync(dateOverride, unitOfWork, cancellationToken);
        }

        // If the folder is unavailable nothing changes; the edit, the decision and the file belong together.
        var result = await PublishDecisionAsync(root, path, envelope, newHash, conflict, saveLocal, now, cancellationToken).ConfigureAwait(false);
        if (result.Outcome == ConflictResolutionOutcome.Resolved)
        {
            changeNotifier?.Publish([new SyncEntityKey(entityType, entityId)]);
        }

        return result;
    }

    private async Task<(ErtSelectionSnapshot? Local, ErtSelectionSnapshot? Remote)> LoadErtSidesAsync(SyncConflictRecord conflict, CancellationToken cancellationToken)
    {
        ErtSelectionSnapshot? local;
        ErtSelectionSnapshot? remote = null;
        if (conflict.EntityType == SyncEntityType.MonthlyErt)
        {
            SyncEntityIdentity.TryParseMonthlyErtId(conflict.EntityId, out var year, out var month);
            var stored = await monthlyErtRepository.GetAsync(year, month, cancellationToken).ConfigureAwait(false);
            local = stored is null ? null : new ErtSelectionSnapshot(stored.State, stored.StartTime, stored.Rides, stored.Note);
            if (conflict is { RemoteIsDeleted: false, RemotePayloadJson: { } json })
            {
                var payload = MonthlyErtSyncPayloadSerializer.Deserialize(json);
                remote = new ErtSelectionSnapshot(payload.State, payload.StartTime, payload.Rides, payload.Note);
            }
        }
        else
        {
            SyncEntityIdentity.TryParseErtDateOverrideId(conflict.EntityId, out var operatingDate);
            var stored = await ertDateOverrideRepository.GetAsync(operatingDate, cancellationToken).ConfigureAwait(false);
            local = stored is null ? null : new ErtSelectionSnapshot(stored.State, stored.StartTime, stored.Rides, stored.Reason);
            if (conflict is { RemoteIsDeleted: false, RemotePayloadJson: { } json })
            {
                var payload = ErtDateOverrideSyncPayloadSerializer.Deserialize(json);
                remote = new ErtSelectionSnapshot(payload.State, payload.StartTime, payload.Rides, payload.Reason);
            }
        }

        return (local, remote);
    }

    private static SyncEnvelope ErtEnvelope(
        SyncEntityType entityType, string entityId, Guid deviceId, DateTimeOffset now, int payloadSchemaVersion, JsonElement payload) => new()
    {
        SyncSchemaVersion = SyncEnvelopeSerializer.CurrentSyncSchemaVersion,
        EntityType = entityType,
        EntityId = entityId,
        DeviceId = deviceId,
        Revision = 0, // numbered when it is published
        ModifiedUtc = now,
        IsDeleted = false,
        PayloadSchemaVersion = payloadSchemaVersion,
        Payload = payload,
    };

    /// <summary>Asked inside the transaction: another window or a sync may have settled this conflict and found another one since.</summary>
    private async Task<bool> IsStillWaitingAsync(SyncConflictRecord conflict, CancellationToken cancellationToken) =>
        await conflictRepository.GetAsync(conflict.EntityType, conflict.EntityId, cancellationToken).ConfigureAwait(false) is { } waiting
        && (waiting.DetectedAtUtc, waiting.RemoteContentHash, waiting.RemoteDeviceId, waiting.RemoteRevision)
            == (conflict.DetectedAtUtc, conflict.RemoteContentHash, conflict.RemoteDeviceId, conflict.RemoteRevision);

    /// <summary>
    /// Sends the version the user chose and records the decision. The file says which version was reviewed; a still newer one isn't included, so its
    /// author is asked instead of overwritten (Phase 43S2). A file that can't be read, or that comes from a newer version of the app, is never replaced.
    /// Everything the database can refuse is written before the file goes out, and all of it is undone when the file can't be written. If the app ends in
    /// the moment between the file and the commit, the conflict is still open; whichever version is chosen then goes to the other computers, because
    /// the next pass finds this computer's own file with other content than it holds (<c>PersonalSyncService.AfterKnownFileAsync</c>).
    /// </summary>
    private async Task<ConflictResolutionResult> PublishDecisionAsync(
        string root, string path, SyncEnvelope envelope, string contentHash, SyncConflictRecord conflict, Func<IUnitOfWork, Task>? saveLocal,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        IDisposable? turn;
        try
        {
            turn = transferGate is null ? null : await transferGate.EnterAsync(root, cancellationToken).ConfigureAwait(false);
        }
        catch (SyncSettingsChangedException)
        {
            return ConflictResolutionResult.SettingsChanged();
        }

        using var held = turn; // taken before the transaction, like every other transfer
        await using var unitOfWork = await unitOfWorkFactory.BeginAsync(cancellationToken).ConfigureAwait(false);
        if (!await IsStillWaitingAsync(conflict, cancellationToken).ConfigureAwait(false))
        {
            return ConflictResolutionResult.NoConflictFound(); // decided in the meantime
        }

        if (saveLocal is not null)
        {
            await saveLocal(unitOfWork).ConfigureAwait(false);
        }

        var current = await stateRepository.GetAsync(envelope.EntityType, envelope.EntityId, cancellationToken).ConfigureAwait(false)
            ?? SyncEntityState.CreateNew(envelope.EntityType, envelope.EntityId, now);
        var isFromSync = conflict.RemoteDeviceId != Guid.Empty;
        var decided = SyncVersions.WithoutConflict(current) with
        {
            LocalRevision = current.LocalRevision + 1, // a version of its own, after every one already counted
            LastRemoteDeviceId = isFromSync ? conflict.RemoteDeviceId : current.LastRemoteDeviceId,
            LastRemoteRevision = isFromSync ? conflict.RemoteRevision : current.LastRemoteRevision,
            UpdatedAtUtc = now,
        };
        await stateRepository.UpsertAsync(decided, unitOfWork, cancellationToken).ConfigureAwait(false);
        await conflictRepository.DeleteAsync(envelope.EntityType, envelope.EntityId, unitOfWork, cancellationToken).ConfigureAwait(false);

        var (outcome, published) = await SyncRecordPublisher.PublishAsync(
            path, envelope, decided, (conflict.RemoteDeviceId, conflict.RemoteRevision), cancellationToken).ConfigureAwait(false);
        if (outcome != SyncPublishOutcome.Published)
        {
            return outcome == SyncPublishOutcome.HeldBack ? ConflictResolutionResult.FileNotReplaceable() : ConflictResolutionResult.ExportUnavailable();
        }

        await stateRepository.UpsertAsync(
            decided with { LocalRevision = Math.Max(decided.LocalRevision, published.Revision), SyncedRevision = published.Revision, SyncedContentHash = contentHash },
            unitOfWork, CancellationToken.None).ConfigureAwait(false);
        await unitOfWork.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        return ConflictResolutionResult.Resolved();
    }

    /// <summary>
    /// The number of this computer's own file if it is exactly the version the user is rejecting now: "Keep This Device" had sent it, and the app
    /// ended before noting that. Noted with the decision, it is a known file, and the chosen version replaces it without another question. Any
    /// other own file wasn't part of what the user saw. 0 when there is none.
    /// </summary>
    private async Task<int> RejectedFileAsync(SyncConflictRecord conflict, CancellationToken cancellationToken)
    {
        var deviceId = deviceIdProvider.GetOrCreateDeviceId();
        var snapshot = await settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (conflict.RemoteDeviceId == Guid.Empty || conflict.RemoteDeviceId == deviceId || snapshot is not { Status: PersonalSyncStatus.Ready, IsOtherFolderThanLastSynced: false, SyncRootPath: { } root })
        {
            return 0;
        }

        var (path, local) = await LocalVersionAsync(root, conflict, cancellationToken).ConfigureAwait(false);
        var file = (await SyncFileReader.ReadJsonAsync<SyncEnvelope>(
            path, SyncEnvelopeSerializer.Options, found => found.SyncSchemaVersion <= SyncEnvelopeSerializer.CurrentSyncSchemaVersion, cancellationToken).ConfigureAwait(false)).Value;
        return file is not null && file.DeviceId == deviceId && SyncVersions.IncludesVersion(file, conflict.RemoteDeviceId, conflict.RemoteRevision)
            && (file.IsDeleted ? local is null : local is { } here && JsonElement.DeepEquals(here, file.Payload)) ? file.Revision : 0;
    }

    /// <summary>Where the record's file is, and what would be sent for the version stored here; null when it is deleted.</summary>
    private async Task<(string Path, JsonElement? Payload)> LocalVersionAsync(string root, SyncConflictRecord conflict, CancellationToken cancellationToken)
    {
        switch (conflict.EntityType)
        {
            case SyncEntityType.AssociateDraft:
                SyncEntityIdentity.TryParseDraftId(conflict.EntityId, out var draftDate);
                var draft = await draftRepository.GetAsync(draftDate, cancellationToken).ConfigureAwait(false);
                return (SyncPathService.GetDraftFilePath(root, draftDate),
                    draft is null ? null : JsonSerializer.SerializeToElement(AssociateDraftPayloadSerializer.Deserialize(draft.PayloadJson), DraftPayloadWriteOptions));
            case SyncEntityType.OperationalNote:
                SyncEntityIdentity.TryParseNoteId(conflict.EntityId, out var noteId);
                var note = await noteRepository.GetByIdAsync(noteId, cancellationToken).ConfigureAwait(false);
                return (SyncPathService.GetOperationalNoteFilePath(root, noteId),
                    note is null ? null : JsonSerializer.SerializeToElement(OperationalNoteSyncPayload.FromDomain(note), OperationalNoteSyncPayloadSerializer.Options));
            case SyncEntityType.MonthlyErt:
                SyncEntityIdentity.TryParseMonthlyErtId(conflict.EntityId, out var year, out var month);
                var monthly = await monthlyErtRepository.GetAsync(year, month, cancellationToken).ConfigureAwait(false);
                return (SyncPathService.GetMonthlyErtFilePath(root, year, month),
                    monthly is null ? null : JsonSerializer.SerializeToElement(MonthlyErtSyncPayload.FromDomain(monthly), MonthlyErtSyncPayloadSerializer.Options));
            default:
                SyncEntityIdentity.TryParseErtDateOverrideId(conflict.EntityId, out var ertDate);
                var ert = await ertDateOverrideRepository.GetAsync(ertDate, cancellationToken).ConfigureAwait(false);
                return (SyncPathService.GetErtDateOverrideFilePath(root, ertDate),
                    ert is null ? null : JsonSerializer.SerializeToElement(ErtDateOverrideSyncPayload.FromDomain(ert), ErtDateOverrideSyncPayloadSerializer.Options));
        }
    }

    /// <summary>
    /// The state after the other version was taken over. One without a number from this folder (it waited there since another sync folder was used, or
    /// didn't come from sync) isn't known to be in the folder, so it counts as a change made here and goes out.
    /// </summary>
    private static SyncEntityState TakenOver(SyncEntityState? state, SyncConflictRecord conflict, string? contentHash, int rejected, DateTimeOffset now)
    {
        if (conflict.RemoteDeviceId != Guid.Empty)
        {
            var received = SyncVersions.Received(state, conflict.EntityType, conflict.EntityId, conflict.RemoteDeviceId, conflict.RemoteRevision, contentHash, now);
            return received with { LocalRevision = Math.Max(received.LocalRevision, rejected), SyncedRevision = rejected };
        }

        var current = state ?? SyncEntityState.CreateNew(conflict.EntityType, conflict.EntityId, now);
        return SyncVersions.WithoutConflict(current) with { LocalRevision = current.LocalRevision + 1, SyncedContentHash = null, UpdatedAtUtc = now };
    }
}
