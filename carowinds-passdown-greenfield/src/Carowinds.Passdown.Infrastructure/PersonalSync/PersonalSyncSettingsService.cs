using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Time;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>
/// <see cref="IPersonalSyncSettingsService"/> composing the local configuration store, folder
/// validator, OneDrive suggestions, and device ID provider into the one snapshot the settings screen
/// renders (Phase 16B §4/§14). The one place that decides whether a folder is new, the known one, another one or unclear
/// (<see cref="JudgeFolderAsync"/>). Only a beginning sync may give a folder a new identity, and only one that is empty.
/// </summary>
public sealed class PersonalSyncSettingsService(
    ISyncConfigurationStore configurationStore,
    ISyncFolderValidator folderValidator,
    IOneDriveLocationSuggestionProvider suggestionProvider,
    IDeviceIdProvider deviceIdProvider,
    IClock clock,
    SyncTransferGate? transferGate = null,
    ISyncEntityStateRepository? stateRepository = null) : IPersonalSyncSettingsService
{
    public Task<PersonalSyncSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default) => LoadAsync(isSync: false, cancellationToken);

    public Task<PersonalSyncSettingsSnapshot> LoadForSyncAsync(CancellationToken cancellationToken = default) => LoadAsync(isSync: true, cancellationToken);

    private async Task<PersonalSyncSettingsSnapshot> LoadAsync(bool isSync, CancellationToken cancellationToken)
    {
        while (true)
        {
            var configuration = await configurationStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await BuildSnapshotAsync(configuration, isSync, cancellationToken).ConfigureAwait(false);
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

        return await ChangeAsync(
            current => current with
            {
                SyncRootPath = syncRootPath,
                // Older settings don't say which folder the identity is from; from now on it isn't taken for the new one's.
                LastKnownSyncRootPath = current is { LastKnownSyncRootPath: null, LastKnownSyncSpaceId: not null } && !IsSamePath(current.SyncRootPath, syncRootPath)
                    ? SyncConfiguration.AnotherFolder
                    : current.LastKnownSyncRootPath,
            },
            cancellationToken).ConfigureAwait(false);
    }

    public Task<PersonalSyncSettingsSnapshot> RestoreIdentityAsync(string syncRootPath, CancellationToken cancellationToken = default) =>
        InFolderAsync(
            syncRootPath,
            async configuration =>
            {
                if (configuration.LastKnownSyncSpaceId is not { } known || !IsSamePath(configuration.LastKnownSyncRootPath, syncRootPath))
                {
                    return;
                }

                var result = await SyncManifestService.WriteIdentityAsync(
                    syncRootPath, known, clock.UtcNow, path => configurationStore.KeepDamagedManifestAsync(path, cancellationToken), cancellationToken).ConfigureAwait(false);
                if (result.Outcome is not (SyncManifestOutcome.Ready or SyncManifestOutcome.UnsupportedVersion))
                {
                    throw new IOException(result.Message ?? "The sync folder's identity could not be written.");
                }
            },
            cancellationToken);

    public Task<PersonalSyncSettingsSnapshot> DecideIdentityAsync(string syncRootPath, Guid foundSyncSpaceId, bool isSameFolder, CancellationToken cancellationToken = default) =>
        InFolderAsync(
            syncRootPath,
            async configuration =>
            {
                var manifest = await SyncManifestService.ReadAsync(syncRootPath, cancellationToken).ConfigureAwait(false);
                if (manifest.Outcome != SyncManifestOutcome.Ready || manifest.SyncSpaceId != foundSyncSpaceId)
                {
                    return; // the choice was about what is no longer there
                }

                if (isSameFolder)
                {
                    // First, so that an interruption in between can only cause a question.
                    await (stateRepository ?? throw new InvalidOperationException("Taking an identity over needs the sync state."))
                        .ForgetRemoteRevisionsAsync(cancellationToken).ConfigureAwait(false);
                }

                await configurationStore.UpdateAsync(
                    current => current.SyncRootPath != syncRootPath || current.LastKnownSyncSpaceId != configuration.LastKnownSyncSpaceId ? current
                        : isSameFolder ? current with { LastKnownSyncSpaceId = foundSyncSpaceId, LastKnownSyncRootPath = syncRootPath }
                        : current with { LastKnownSyncRootPath = SyncConfiguration.AnotherFolder },
                    cancellationToken).ConfigureAwait(false);
            },
            cancellationToken);

    /// <summary>One change that belongs to the folder on screen, in its turn. Whatever comes of it, the result shows what is there afterwards.</summary>
    private async Task<PersonalSyncSettingsSnapshot> InFolderAsync(string root, Func<SyncConfiguration, Task> change, CancellationToken cancellationToken)
    {
        try
        {
            using var turn = transferGate is null ? null : await transferGate.TryEnterAsync(root, cancellationToken).ConfigureAwait(false);
            if (transferGate is not null && turn is null)
            {
                throw new IOException(Busy);
            }

            var configuration = await configurationStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (configuration.PersonalSyncEnabled && configuration.SyncRootPath == root
                && (await folderValidator.ValidateAsync(root, cancellationToken).ConfigureAwait(false)).Outcome == SyncFolderValidationOutcome.Valid)
            {
                await change(configuration).ConfigureAwait(false);
            }
        }
        catch (SyncSettingsChangedException)
        {
            // Another folder was chosen meanwhile.
        }

        return await LoadAsync(cancellationToken).ConfigureAwait(false);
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
            return await BuildSnapshotAsync(updated, isSync: false, cancellationToken).ConfigureAwait(false);
        }
        catch (SyncSettingsChangedException)
        {
            return await LoadAsync(cancellationToken).ConfigureAwait(false); // a newer choice, perhaps in another window
        }
    }

    private const string Busy = "The sync folder is still in use by a sync that has not ended. It is checked again after the next sync.";

    private PersonalSyncSettingsSnapshot Snapshot(SyncConfiguration configuration, PersonalSyncStatus status, string? detail) =>
        new(configuration.PersonalSyncEnabled, configuration.SyncRootPath, status, detail, suggestionProvider.GetSuggestedRoots(), deviceIdProvider.GetOrCreateDeviceId());

    private async Task<PersonalSyncSettingsSnapshot> BuildSnapshotAsync(SyncConfiguration configuration, bool isSync, CancellationToken cancellationToken)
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

        // Checking the folder writes to it (a probe, and for a sync the manifest of a new one), so it takes a turn like every transfer.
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

        var folder = await JudgeFolderAsync(configuration, isSync, cancellationToken).ConfigureAwait(false);
        return new PersonalSyncSettingsSnapshot(
            true, configuration.SyncRootPath, folder.Status, folder.Detail, suggestions, deviceId, folder.Identity,
            // Without an identity there was no sync with this folder yet either.
            folder.Status == PersonalSyncStatus.Ready && (folder.Identity is null || (configuration.LastKnownSyncSpaceId is { } last && last != folder.Identity)),
            folder.Pause);
    }

    private readonly record struct FolderJudgement(PersonalSyncStatus Status, string? Detail = null, Guid? Identity = null, SyncFolderPause Pause = SyncFolderPause.None);

    private async Task<FolderJudgement> JudgeFolderAsync(SyncConfiguration configuration, bool isSync, CancellationToken cancellationToken)
    {
        var root = configuration.SyncRootPath!;
        var isKnownFolder = configuration.LastKnownSyncSpaceId is not null && IsSamePath(configuration.LastKnownSyncRootPath, root);
        var mayBeKnownFolder = isKnownFolder || configuration is { LastKnownSyncSpaceId: not null, LastKnownSyncRootPath: null }; // settings of RC.17 and earlier

        var manifest = await SyncManifestService.ReadAsync(root, cancellationToken).ConfigureAwait(false);
        var isUnclear = manifest.Outcome == SyncManifestOutcome.Malformed
            || (manifest.Outcome is SyncManifestOutcome.Missing or SyncManifestOutcome.WithoutIdentity && mayBeKnownFolder);
        if (manifest.Outcome is SyncManifestOutcome.Missing or SyncManifestOutcome.WithoutIdentity && !isUnclear)
        {
            try
            {
                isUnclear = !SyncManifestService.IsEmptySyncFolder(root, besidesManifest: manifest.Outcome == SyncManifestOutcome.WithoutIdentity);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new FolderJudgement(PersonalSyncStatus.FolderUnavailable, "The sync folder can't be read right now.");
            }
        }

        if (isUnclear)
        {
            var problem = manifest.Outcome == SyncManifestOutcome.Missing ? "is missing" : "is damaged";
            return new FolderJudgement(
                PersonalSyncStatus.Paused,
                $"The file that identifies this sync folder (manifest.json) {problem}. Nothing is sent, received or changed until it is back. OneDrive may still be loading it; sync then continues by itself."
                + (isKnownFolder ? string.Empty
                    : " This computer can't tell for certain which identity belongs to this folder. If the file doesn't come back, restore it on a computer that has synced with this folder, or choose another folder."),
                Pause: isKnownFolder ? SyncFolderPause.IdentityCanBeRestored : SyncFolderPause.IdentityUnknown);
        }

        if (manifest.Outcome is SyncManifestOutcome.Missing or SyncManifestOutcome.WithoutIdentity) // new, or set up before folders had an identity and never used
        {
            if (!isSync)
            {
                return new FolderJudgement(PersonalSyncStatus.Ready, "The first sync sets up this folder.");
            }

            manifest = await SyncManifestService.WriteIdentityAsync(root, Guid.NewGuid(), clock.UtcNow, keepDamaged: null, cancellationToken).ConfigureAwait(false);
        }

        return manifest.Outcome switch
        {
            SyncManifestOutcome.Ready when mayBeKnownFolder && manifest.SyncSpaceId != configuration.LastKnownSyncSpaceId =>
                new FolderJudgement(
                    PersonalSyncStatus.Paused,
                    "This sync folder has a different identity from the one this computer last synced with. Nothing is sent, received or changed until you choose. It can also stay paused.",
                    manifest.SyncSpaceId, SyncFolderPause.OtherIdentity),
            SyncManifestOutcome.Ready => new FolderJudgement(PersonalSyncStatus.Ready, Identity: manifest.SyncSpaceId),
            SyncManifestOutcome.UnsupportedVersion => new FolderJudgement(PersonalSyncStatus.ConfigurationError, manifest.Message),
            _ => new FolderJudgement(PersonalSyncStatus.FolderUnavailable, manifest.Message ?? "The sync folder has just changed. It is looked at again with the next sync."),
        };
    }

    private static bool IsSamePath(string? one, string? other) =>
        !string.IsNullOrEmpty(one) && !string.IsNullOrEmpty(other)
        && string.Equals(Path.TrimEndingDirectorySeparator(one), Path.TrimEndingDirectorySeparator(other), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
