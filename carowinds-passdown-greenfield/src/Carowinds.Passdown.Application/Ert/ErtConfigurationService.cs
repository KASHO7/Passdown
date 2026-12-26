using Carowinds.Passdown.Application.Changes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Domain.Ert;

namespace Carowinds.Passdown.Application.Ert;

/// <summary>Caller-supplied content for saving a month's Early Ride Time configuration (Phase 17B spec Part 2). No <see cref="MonthlyErtConfiguration.ModifiedUtc"/> — owned exclusively by <see cref="IErtConfigurationService"/>.</summary>
public sealed record MonthlyErtDraft(
    int Year,
    int Month,
    ErtConfigurationState State,
    TimeOnly? StartTime,
    IReadOnlyList<string> Rides,
    string? Note);

/// <summary>Caller-supplied content for saving a date's Early Ride Time override (Phase 17B spec Part 3).</summary>
public sealed record ErtDateOverrideDraft(
    DateOnly OperatingDate,
    ErtConfigurationState State,
    TimeOnly? StartTime,
    IReadOnlyList<string> Rides,
    string? Reason);

/// <summary>
/// Application-layer seam for monthly Early Ride Time configuration and date overrides (Phase 17B
/// spec Part 20) — owns validation, normalization, and monthly/override save semantics. Depends only
/// on the two repositories and <see cref="IClock"/>, mirroring <see cref="OperationalNotes.OperationalNotesService"/>;
/// resolution (read-side precedence) is deliberately a separate seam, <see cref="IEffectiveErtResolver"/>,
/// so a caller that only needs the effective value never pulls in save/validate concerns.
/// </summary>
public interface IErtConfigurationService
{
    Task<MonthlyErtConfiguration?> GetMonthlyAsync(int year, int month, CancellationToken cancellationToken = default);

    /// <summary>Validates and upserts the month's configuration (spec Part 33). A month is always a full replace — there is no field-level partial update.</summary>
    Task<MonthlyErtConfiguration> SaveMonthlyAsync(MonthlyErtDraft draft, CancellationToken cancellationToken = default);

    Task<ErtDateOverride?> GetOverrideAsync(DateOnly operatingDate, CancellationToken cancellationToken = default);

    Task<ErtDateOverride> SaveOverrideAsync(ErtDateOverrideDraft draft, CancellationToken cancellationToken = default);

    /// <summary>Removes the date's override so the date immediately falls back to the monthly default (spec Part 8/28). A no-op when no override exists.</summary>
    Task RemoveOverrideAsync(DateOnly operatingDate, CancellationToken cancellationToken = default);

    /// <summary>
    /// Phase 18B REL-004: the Early Ride Time editor's save. <paramref name="expectedContentHash"/> is
    /// <see cref="ContentHashOf(MonthlyErtConfiguration?)"/> of the record the editor opened with. If the
    /// stored month has changed since (Personal Sync), the editor's values are still saved but the
    /// changed version is preserved as an explicit Personal Sync conflict — never silently overwritten.
    /// </summary>
    Task<ErtEditorSaveResult> SaveMonthlyFromEditorAsync(MonthlyErtDraft draft, string? expectedContentHash, CancellationToken cancellationToken = default);

    /// <summary>Phase 18B REL-004: <see cref="SaveMonthlyFromEditorAsync"/>'s date-override counterpart.</summary>
    Task<ErtEditorSaveResult> SaveOverrideFromEditorAsync(ErtDateOverrideDraft draft, string? expectedContentHash, CancellationToken cancellationToken = default);

    /// <summary>Phase 18B REL-004: removal from the editor — a removal on top of a version that changed since the editor opened is preserved as a conflict (this device: deleted; other device: the changed version).</summary>
    Task<ErtEditorSaveResult> RemoveOverrideFromEditorAsync(DateOnly operatingDate, string? expectedContentHash, CancellationToken cancellationToken = default);

    /// <summary>The canonical Personal Sync content hash of a stored monthly record (<see langword="null"/> when none) — an editor's expected base.</summary>
    static string? ContentHashOf(MonthlyErtConfiguration? configuration) =>
        configuration is null ? null : SyncContentHash.ComputeMonthlyErtHash(MonthlyErtSyncPayload.FromDomain(configuration));

    /// <summary>The canonical Personal Sync content hash of a stored date override (<see langword="null"/> when none).</summary>
    static string? ContentHashOf(ErtDateOverride? dateOverride) =>
        dateOverride is null ? null : SyncContentHash.ComputeErtDateOverrideHash(ErtDateOverrideSyncPayload.FromDomain(dateOverride));
}

/// <summary>Phase 18B REL-004: <see cref="ContentHash"/> is the editor's new base (<see langword="null"/> after a removal); <see cref="ConflictDetected"/> means the stored version had changed underneath the editor and is now an explicit Personal Sync conflict.</summary>
public sealed record ErtEditorSaveResult(string? ContentHash, bool ConflictDetected);

/// <inheritdoc cref="IErtConfigurationService"/>
public sealed class ErtConfigurationService(
    IMonthlyErtRepository monthlyRepository,
    IErtDateOverrideRepository overrideRepository,
    IClock clock,
    ISyncChangeTracker? syncChangeTracker = null,
    IUnitOfWorkFactory? unitOfWorkFactory = null,
    OpenEditorConflictRecorder? openEditorConflictRecorder = null,
    IDataChangeNotifier? dataChangeNotifier = null) : IErtConfigurationService
{
    public Task<MonthlyErtConfiguration?> GetMonthlyAsync(int year, int month, CancellationToken cancellationToken = default) =>
        monthlyRepository.GetAsync(year, month, cancellationToken);

    public async Task<MonthlyErtConfiguration> SaveMonthlyAsync(MonthlyErtDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ValidateMonth(draft.Month);

        var (state, startTime, rides) = Normalize(draft.State, draft.StartTime, draft.Rides);
        var configuration = new MonthlyErtConfiguration(
            draft.Year,
            draft.Month,
            state,
            startTime,
            rides,
            NormalizeNote(draft.Note),
            clock.UtcNow);

        await StoreAsync(
            SyncEntityType.MonthlyErt, SyncEntityIdentity.ForMonthlyErt(draft.Year, draft.Month),
            unitOfWork => monthlyRepository.UpsertAsync(configuration, unitOfWork, cancellationToken), cancellationToken).ConfigureAwait(false);
        return configuration;
    }

    public Task<ErtDateOverride?> GetOverrideAsync(DateOnly operatingDate, CancellationToken cancellationToken = default) =>
        overrideRepository.GetAsync(operatingDate, cancellationToken);

    public async Task<ErtDateOverride> SaveOverrideAsync(ErtDateOverrideDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var (state, startTime, rides) = Normalize(draft.State, draft.StartTime, draft.Rides);
        var dateOverride = new ErtDateOverride(
            draft.OperatingDate,
            state,
            startTime,
            rides,
            NormalizeNote(draft.Reason),
            clock.UtcNow);

        await StoreAsync(
            SyncEntityType.ErtDateOverride, SyncEntityIdentity.ForErtDateOverride(draft.OperatingDate),
            unitOfWork => overrideRepository.UpsertAsync(dateOverride, unitOfWork, cancellationToken), cancellationToken).ConfigureAwait(false);
        return dateOverride;
    }

    public async Task RemoveOverrideAsync(DateOnly operatingDate, CancellationToken cancellationToken = default)
    {
        var existing = await overrideRepository.GetAsync(operatingDate, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return;
        }

        await StoreAsync(
            SyncEntityType.ErtDateOverride, SyncEntityIdentity.ForErtDateOverride(operatingDate),
            unitOfWork => overrideRepository.DeleteAsync(operatingDate, unitOfWork, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task<ErtEditorSaveResult> SaveMonthlyFromEditorAsync(MonthlyErtDraft draft, string? expectedContentHash, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ValidateMonth(draft.Month);

        var (state, startTime, rides) = Normalize(draft.State, draft.StartTime, draft.Rides);
        var configuration = new MonthlyErtConfiguration(draft.Year, draft.Month, state, startTime, rides, NormalizeNote(draft.Note), clock.UtcNow);
        var newHash = IErtConfigurationService.ContentHashOf(configuration);

        var conflict = await SaveConditionallyAsync(
            SyncEntityType.MonthlyErt,
            SyncEntityIdentity.ForMonthlyErt(draft.Year, draft.Month),
            expectedContentHash,
            newHash,
            async () =>
            {
                var stored = await monthlyRepository.GetAsync(draft.Year, draft.Month, cancellationToken).ConfigureAwait(false);
                return stored is null
                    ? null
                    : new DivergedStoredVersion(
                        MonthlyErtSyncPayloadSerializer.Serialize(MonthlyErtSyncPayload.FromDomain(stored)),
                        MonthlyErtSyncPayload.CurrentSchemaVersion,
                        IErtConfigurationService.ContentHashOf(stored),
                        stored.ModifiedUtc);
            },
            unitOfWork => monthlyRepository.UpsertAsync(configuration, unitOfWork, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        return new ErtEditorSaveResult(newHash, conflict);
    }

    public async Task<ErtEditorSaveResult> SaveOverrideFromEditorAsync(ErtDateOverrideDraft draft, string? expectedContentHash, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var (state, startTime, rides) = Normalize(draft.State, draft.StartTime, draft.Rides);
        var dateOverride = new ErtDateOverride(draft.OperatingDate, state, startTime, rides, NormalizeNote(draft.Reason), clock.UtcNow);
        var newHash = IErtConfigurationService.ContentHashOf(dateOverride);

        var conflict = await SaveConditionallyAsync(
            SyncEntityType.ErtDateOverride,
            SyncEntityIdentity.ForErtDateOverride(draft.OperatingDate),
            expectedContentHash,
            newHash,
            () => ReadStoredOverrideAsync(draft.OperatingDate, cancellationToken),
            unitOfWork => overrideRepository.UpsertAsync(dateOverride, unitOfWork, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        return new ErtEditorSaveResult(newHash, conflict);
    }

    public async Task<ErtEditorSaveResult> RemoveOverrideFromEditorAsync(DateOnly operatingDate, string? expectedContentHash, CancellationToken cancellationToken = default)
    {
        var conflict = await SaveConditionallyAsync(
            SyncEntityType.ErtDateOverride,
            SyncEntityIdentity.ForErtDateOverride(operatingDate),
            expectedContentHash,
            newContentHash: null,
            () => ReadStoredOverrideAsync(operatingDate, cancellationToken),
            unitOfWork => overrideRepository.DeleteAsync(operatingDate, unitOfWork, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        return new ErtEditorSaveResult(null, conflict);
    }

    private async Task<DivergedStoredVersion?> ReadStoredOverrideAsync(DateOnly operatingDate, CancellationToken cancellationToken)
    {
        var stored = await overrideRepository.GetAsync(operatingDate, cancellationToken).ConfigureAwait(false);
        return stored is null
            ? null
            : new DivergedStoredVersion(
                ErtDateOverrideSyncPayloadSerializer.Serialize(ErtDateOverrideSyncPayload.FromDomain(stored)),
                ErtDateOverrideSyncPayload.CurrentSchemaVersion,
                IErtConfigurationService.ContentHashOf(stored),
                stored.ModifiedUtc);
    }

    /// <summary>
    /// Phase 18B REL-004: read-compare-write under one write-locked unit of work. Returns whether the
    /// stored version had diverged from <paramref name="expectedContentHash"/> (and from what is being
    /// written) — in which case the write still happens and the diverged version is preserved as a
    /// conflict. A stored version that is already absent when removing, or already identical to what
    /// is being written, is convergent, not a conflict.
    /// </summary>
    private async Task<bool> SaveConditionallyAsync(
        SyncEntityType entityType,
        string entityId,
        string? expectedContentHash,
        string? newContentHash,
        Func<Task<DivergedStoredVersion?>> readStored,
        Func<IUnitOfWork, Task> write,
        CancellationToken cancellationToken)
    {
        if (unitOfWorkFactory is null || openEditorConflictRecorder is null)
        {
            // Composition without persistence-transaction support (unit tests of unrelated behavior).
            await StoreAsync(entityType, entityId, unitOfWork => write(unitOfWork!), cancellationToken).ConfigureAwait(false);
            return false;
        }

        var conflict = false;
        await using (var unitOfWork = await unitOfWorkFactory.BeginAsync(cancellationToken).ConfigureAwait(false))
        {
            var stored = await readStored().ConfigureAwait(false);
            var storedHash = stored?.ContentHash;

            if (stored is null && newContentHash is null)
            {
                return false; // Removing something that is already gone — nothing to write, nothing lost.
            }

            await write(unitOfWork).ConfigureAwait(false);

            if (!string.Equals(storedHash, expectedContentHash, StringComparison.Ordinal)
                && !string.Equals(storedHash, newContentHash, StringComparison.Ordinal))
            {
                await openEditorConflictRecorder.RecordAsync(
                    entityType,
                    entityId,
                    stored ?? new DivergedStoredVersion(null, null, null, clock.UtcNow),
                    unitOfWork,
                    cancellationToken).ConfigureAwait(false);
                conflict = true;
            }

            await CountAndCommitAsync(entityType, entityId, unitOfWork, cancellationToken).ConfigureAwait(false);
        }

        AnnounceChange();
        return conflict;
    }

    private async Task StoreAsync(SyncEntityType entityType, string entityId, Func<IUnitOfWork?, Task> write, CancellationToken cancellationToken)
    {
        await using (var unitOfWork = unitOfWorkFactory is null ? null : await unitOfWorkFactory.BeginAsync(cancellationToken).ConfigureAwait(false))
        {
            await write(unitOfWork).ConfigureAwait(false);
            await CountAndCommitAsync(entityType, entityId, unitOfWork, cancellationToken).ConfigureAwait(false);
        }

        AnnounceChange();
    }

    /// <summary>The record and its count for Personal Sync are stored together or not at all (<see cref="ISyncChangeTracker"/>).</summary>
    private async Task CountAndCommitAsync(SyncEntityType entityType, string entityId, IUnitOfWork? unitOfWork, CancellationToken cancellationToken)
    {
        if (syncChangeTracker is not null)
        {
            await syncChangeTracker.MarkLocalChangeAsync(entityType, entityId, unitOfWork, cancellationToken).ConfigureAwait(false);
        }

        if (unitOfWork is not null)
        {
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>After the commit: asks for a sync pass and lets local projections (the Dashboard's Early Ride Time, Phase 19A) read it again.</summary>
    private void AnnounceChange()
    {
        syncChangeTracker?.RequestSync();
        dataChangeNotifier?.Publish(new DataChange(DataChangeKind.EarlyRideTime));
    }

    private static void ValidateMonth(int month)
    {
        if (month is < 1 or > 12)
        {
            throw new ArgumentOutOfRangeException(nameof(month), month, "Month must be between 1 and 12.");
        }
    }

    /// <summary>
    /// Spec Part 33 (revised Phase 17D Part 1): a configuration must never be simultaneously "no ERT"
    /// and carry a start time/rides, so <see cref="ErtConfigurationState.NoErt"/> always clears
    /// <see cref="TimeOnly"/>/rides. <see cref="ErtConfigurationState.Configured"/> no longer requires
    /// a start time (Phase 17D removes the routine ERT time field from normal configuration/display —
    /// associates already know Early Ride happens 30 minutes before park open) — <paramref name="startTime"/>
    /// is accepted only for backward compatibility with any value a caller still supplies (e.g. a
    /// pre-17D remote sync payload) and is never required. Rides are trimmed, blank entries dropped,
    /// and case-insensitive duplicates collapsed to the first occurrence — an empty ride list is
    /// otherwise allowed, since a month/date can legitimately be marked Configured with only a note.
    /// </summary>
    private static (ErtConfigurationState State, TimeOnly? StartTime, IReadOnlyList<string> Rides) Normalize(
        ErtConfigurationState state, TimeOnly? startTime, IReadOnlyList<string>? rides)
    {
        if (state == ErtConfigurationState.NoErt)
        {
            return (state, null, []);
        }

        var normalizedRides = (rides ?? [])
            .Select(ride => ride.Trim())
            .Where(ride => ride.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return (state, startTime, normalizedRides);
    }

    private static string? NormalizeNote(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();
}
