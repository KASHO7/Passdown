namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>
/// Persisted local Personal Sync configuration (Phase 16B §2). Never a credential, Microsoft account
/// identifier, or cloud token. The user's explicit folder choice (<see cref="SyncRootPath"/>) is
/// authoritative; nothing here is ever inferred or silently changed by a background process.
/// </summary>
/// <param name="LastKnownSyncSpaceId">
/// Phase 16F §19/§20: the <see cref="SyncManifest.SyncSpaceId"/> this device last reconciled
/// <see cref="SyncRootPath"/> against — null until the first successful sync pass against a folder.
/// When a sync pass finds the current folder's manifest carries a *different* <see cref="SyncManifest.SyncSpaceId"/>
/// than this (a folder switch to a different, possibly-empty sync universe — including switching back
/// to an old one that was itself later reset), the pass must not trust any existing
/// <see cref="SyncEntityState.SyncedContentHash"/> as meaning "already shared with this folder"; see
/// <c>PersonalSyncService</c>'s folder-switch reconciliation. Itself local/device state — never
/// synced, exactly like <see cref="SyncRootPath"/> (Phase 16A §A).
/// </param>
/// <param name="LastKnownSyncRootPath">
/// The folder <paramref name="LastKnownSyncSpaceId"/> was found in, so that a missing or other identity there isn't taken for a new folder.
/// Null in settings of RC.17 and earlier until the next sync; <see cref="AnotherFolder"/> when the identity doesn't belong to the chosen folder.
/// </param>
public sealed record SyncConfiguration(bool PersonalSyncEnabled, string? SyncRootPath, Guid? LastKnownSyncSpaceId = null, string? LastKnownSyncRootPath = null)
{
    public const string AnotherFolder = "";

    /// <summary>When the sync last noted something about a finalized record (<see cref="HistoryRecovery"/>). Null in settings of RC.17 and earlier.</summary>
    public DateTimeOffset? NewestHistoryStateUtc { get; init; }

    /// <summary>The database was lost or replaced by an older copy: finalized records up to this time may still come back with the next complete sync.</summary>
    public DateTimeOffset? RecoverUntilUtc { get; init; }

    /// <summary>What remains of that after a complete sync: the dates whose files are known and whose record could not be taken back yet.</summary>
    public IReadOnlyList<DateOnly>? RecoverDates { get; init; }

    /// <summary>
    /// This database has used more than one folder. What this computer once sent to this one and doesn't have may have been deleted meanwhile, so
    /// drafts, notes and Early Ride Times return only after a question. Ends when a new database is noticed.
    /// </summary>
    public bool OwnFilesMayBeDeleted { get; init; }

    /// <summary>The default when no configuration has ever been saved — sync stays off until a user explicitly turns it on (spec: "Sync disabled must remain the default").</summary>
    public static SyncConfiguration Disabled { get; } = new(false, null);
}

/// <summary>Local persistence for <see cref="SyncConfiguration"/> — one small settings file, never a synced one (it is itself device/operational state, Phase 16A §A).</summary>
public interface ISyncConfigurationStore
{
    /// <summary>Never throws for a missing or malformed file — returns <see cref="SyncConfiguration.Disabled"/> instead, so a corrupt settings file can never block normal app startup.</summary>
    Task<SyncConfiguration> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(SyncConfiguration configuration, CancellationToken cancellationToken = default);

    /// <summary>Copies a damaged manifest beside the settings file before it is replaced. Stores held in memory keep nothing.</summary>
    Task KeepDamagedManifestAsync(string manifestPath, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// Changes only what <paramref name="change"/> changes in the configuration stored at that moment. The user's choices and the sync pass's own
    /// note of the last folder share one file, so neither may write back a copy it read earlier. The app's store lets nobody in between, other
    /// windows included; this plain version is for stores held in memory.
    /// </summary>
    async Task<SyncConfiguration> UpdateAsync(Func<SyncConfiguration, SyncConfiguration> change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        var updated = change(await LoadAsync(cancellationToken).ConfigureAwait(false));
        await SaveAsync(updated, cancellationToken).ConfigureAwait(false);
        return updated;
    }
}
