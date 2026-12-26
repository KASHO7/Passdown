using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>
/// <see cref="IPersonalSyncSettingsService"/> composing the local configuration store, folder
/// validator, OneDrive suggestions, and device ID provider into the one snapshot the settings screen
/// renders (Phase 16B §4/§14). The manifest is only ever created/validated
/// (<see cref="SyncManifestService.EnsureManifestAsync"/>) when sync is enabled with a folder that
/// already validated — never on a disabled or unconfigured load, matching spec §12.
/// </summary>
public sealed class PersonalSyncSettingsService(
    ISyncConfigurationStore configurationStore,
    ISyncFolderValidator folderValidator,
    IOneDriveLocationSuggestionProvider suggestionProvider,
    IDeviceIdProvider deviceIdProvider,
    IClock clock,
    SyncTransferGate? transferGate = null) : IPersonalSyncSettingsService
{
    public async Task<PersonalSyncSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            var configuration = await configurationStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await BuildSnapshotAsync(configuration, cancellationToken).ConfigureAwait(false);
            }
            catch (SyncSettingsChangedException)
            {
                // Changed since this reading began: the earlier folder is left alone, and what is stored now is shown.
            }
        }
    }

    public async Task<PersonalSyncSettingsSnapshot> SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        return await ChangeAsync(current => current with { PersonalSyncEnabled = enabled }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PersonalSyncSettingsSnapshot> SetSyncRootAsync(string syncRootPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(syncRootPath);

        return await ChangeAsync(current => current with { SyncRootPath = syncRootPath }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stored first, so that a running sync starts no further transfer; then waits for the one that is under way.</summary>
    private async Task<PersonalSyncSettingsSnapshot> ChangeAsync(Func<SyncConfiguration, SyncConfiguration> change, CancellationToken cancellationToken)
    {
        var updated = await configurationStore.UpdateAsync(change, cancellationToken).ConfigureAwait(false);
        if (transferGate is not null && !await transferGate.WaitForRunningTransferAsync(cancellationToken).ConfigureAwait(false))
        {
            return Snapshot(updated, updated.PersonalSyncEnabled ? PersonalSyncStatus.FolderUnavailable : PersonalSyncStatus.Off, updated.PersonalSyncEnabled ? Busy : null);
        }

        try
        {
            return await BuildSnapshotAsync(updated, cancellationToken).ConfigureAwait(false);
        }
        catch (SyncSettingsChangedException)
        {
            return await LoadAsync(cancellationToken).ConfigureAwait(false); // a newer choice, perhaps in another window
        }
    }

    private const string Busy = "The sync folder is still in use by a sync that has not ended. It is checked again after the next sync.";

    private PersonalSyncSettingsSnapshot Snapshot(SyncConfiguration configuration, PersonalSyncStatus status, string? detail) =>
        new(configuration.PersonalSyncEnabled, configuration.SyncRootPath, status, detail, suggestionProvider.GetSuggestedRoots(), deviceIdProvider.GetOrCreateDeviceId());

    private async Task<PersonalSyncSettingsSnapshot> BuildSnapshotAsync(SyncConfiguration configuration, CancellationToken cancellationToken)
    {
        var deviceId = deviceIdProvider.GetOrCreateDeviceId();
        var suggestions = suggestionProvider.GetSuggestedRoots();

        if (!configuration.PersonalSyncEnabled)
        {
            return new PersonalSyncSettingsSnapshot(false, configuration.SyncRootPath, PersonalSyncStatus.Off, null, suggestions, deviceId);
        }

        if (string.IsNullOrWhiteSpace(configuration.SyncRootPath))
        {
            return new PersonalSyncSettingsSnapshot(true, null, PersonalSyncStatus.NotConfigured, null, suggestions, deviceId);
        }

        // Checking the folder writes to it (a probe, and the manifest of a new one), so it takes a turn like every transfer.
        using var turn = transferGate is null ? null : await transferGate.TryEnterAsync(configuration.SyncRootPath, cancellationToken).ConfigureAwait(false);
        if (transferGate is not null && turn is null)
        {
            return Snapshot(configuration, PersonalSyncStatus.FolderUnavailable, Busy);
        }

        var validation = await folderValidator.ValidateAsync(configuration.SyncRootPath, cancellationToken).ConfigureAwait(false);

        if (validation.Outcome == SyncFolderValidationOutcome.Invalid)
        {
            return new PersonalSyncSettingsSnapshot(true, configuration.SyncRootPath, PersonalSyncStatus.ConfigurationError, validation.Message, suggestions, deviceId);
        }

        if (validation.Outcome == SyncFolderValidationOutcome.Unavailable)
        {
            return new PersonalSyncSettingsSnapshot(true, configuration.SyncRootPath, PersonalSyncStatus.FolderUnavailable, validation.Message, suggestions, deviceId);
        }

        var manifestResult = await SyncManifestService.EnsureManifestAsync(configuration.SyncRootPath, clock.UtcNow, cancellationToken).ConfigureAwait(false);

        return manifestResult.Outcome switch
        {
            SyncManifestEnsureOutcome.Ready =>
                new PersonalSyncSettingsSnapshot(true, configuration.SyncRootPath, PersonalSyncStatus.Ready, null, suggestions, deviceId, manifestResult.SyncSpaceId,
                    configuration.LastKnownSyncSpaceId is { } last && manifestResult.SyncSpaceId is { } current && current != Guid.Empty && last != current),
            SyncManifestEnsureOutcome.Unavailable =>
                new PersonalSyncSettingsSnapshot(true, configuration.SyncRootPath, PersonalSyncStatus.FolderUnavailable, manifestResult.Message, suggestions, deviceId),
            _ =>
                new PersonalSyncSettingsSnapshot(true, configuration.SyncRootPath, PersonalSyncStatus.ConfigurationError, manifestResult.Message, suggestions, deviceId),
        };
    }
}
