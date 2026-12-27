namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>The small set of states the Personal Sync settings screen shows (Phase 16B §14) — deliberately not "last sync time"/"sync now"/conflict count/device list, all of which belong to a later phase.</summary>
public enum PersonalSyncStatus
{
    Off,
    NotConfigured,
    Ready,
    FolderUnavailable,
    ConfigurationError,

    /// <summary>The folder's identity is missing, damaged or another one than this computer knows: nothing is sent, received or forgotten (<see cref="SyncFolderPause"/>).</summary>
    Paused,
}

/// <summary>Why the sync is paused, and with it what the user may choose. It can always stay paused, and goes on by itself when the known identity is back.</summary>
public enum SyncFolderPause
{
    None,

    /// <summary>No usable identity in the folder, and this computer can't tell for certain which one belongs to it. No choice is offered.</summary>
    IdentityUnknown,

    /// <summary>No usable identity in the folder, but this computer knows it and can put it back.</summary>
    IdentityCanBeRestored,

    /// <summary>The folder has a valid identity, but not the one this computer last found there.</summary>
    OtherIdentity,
}

/// <summary>Everything the Personal Sync settings screen needs to render, computed fresh on every load/change — never cached longer than one call.</summary>
/// <param name="SyncSpaceId">Phase 16F §20: the current folder's manifest identity, populated when <paramref name="Status"/> is <see cref="PersonalSyncStatus.Ready"/> (null while the first sync still has to set up the folder), and the one found for <see cref="SyncFolderPause.OtherIdentity"/>.</param>
/// <param name="IsOtherFolderThanLastSynced">The numbers this computer has recorded belong to another folder until the next sync has compared them; no decision may be sent before.</param>
public sealed record PersonalSyncSettingsSnapshot(
    bool PersonalSyncEnabled,
    string? SyncRootPath,
    PersonalSyncStatus Status,
    string? StatusDetail,
    IReadOnlyList<string> SuggestedRoots,
    Guid DeviceId,
    Guid? SyncSpaceId = null,
    bool IsOtherFolderThanLastSynced = false,
    SyncFolderPause Pause = SyncFolderPause.None);

/// <summary>
/// Orchestrates the local sync configuration, folder validation, OneDrive suggestions, and device ID
/// behind the Personal Sync settings screen (Phase 16B §4/§14). Never exports/imports a draft,
/// Operational Note, or finalized passdown — that begins in 16C.
/// </summary>
public interface IPersonalSyncSettingsService
{
    /// <summary>Only reads the folder's identity.</summary>
    Task<PersonalSyncSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>The same for a sync that is about to begin, the only one that may give a new, empty folder its identity.</summary>
    Task<PersonalSyncSettingsSnapshot> LoadForSyncAsync(CancellationToken cancellationToken = default) => LoadAsync(cancellationToken);

    Task<PersonalSyncSettingsSnapshot> SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default);

    Task<PersonalSyncSettingsSnapshot> SetSyncRootAsync(string syncRootPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// For <see cref="SyncFolderPause.IdentityCanBeRestored"/>: writes the known identity back. What was synced stays noted. A valid manifest that has
    /// appeared meanwhile is left alone, and the result shows it.
    /// </summary>
    /// <exception cref="IOException">The manifest could not be written.</exception>
    Task<PersonalSyncSettingsSnapshot> RestoreIdentityAsync(string syncRootPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// For <see cref="SyncFolderPause.OtherIdentity"/>, about exactly the identity that was shown. The same folder: the identity is taken over and what
    /// was synced stays noted. Another folder: the next sync compares everything anew, and deletions not sent yet are forgotten.
    /// </summary>
    Task<PersonalSyncSettingsSnapshot> DecideIdentityAsync(string syncRootPath, Guid foundSyncSpaceId, bool isSameFolder, CancellationToken cancellationToken = default);
}
