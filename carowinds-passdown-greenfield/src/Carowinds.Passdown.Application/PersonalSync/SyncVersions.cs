namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>
/// Phase 43S2: which versions a shared file was made from. "Unchanged since I last shared" doesn't prove that the other computer had
/// this version when it made its own; <see cref="SyncEnvelope.Includes"/> does. Pure rules, no file or database access.
/// </summary>
public static class SyncVersions
{
    /// <summary>Noted instead of another computer's number when that can't be relied on any more (<see cref="ISyncEntityStateRepository.ForgetRemoteRevisionsAsync"/>). Real ones start at 1.</summary>
    public const int UnknownRevision = 0;

    /// <summary>
    /// Whether the file holds exactly what was last shared, seen while its number is unknown: then it is the version taken in before, whatever its number is now.
    /// </summary>
    public static bool IsSharedVersionUnderUnknownNumber(SyncEnvelope envelope, string contentHash, SyncEntityState? state)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return state is { LastRemoteRevision: UnknownRevision, ConflictState: SyncConflictState.None, SyncedContentHash: { } shared }
            && string.Equals(shared, envelope.IsDeleted ? SyncContentHash.TombstoneMarker : contentHash, StringComparison.Ordinal);
    }

    /// <summary>Whether the file was made from <paramref name="deviceId"/>'s <paramref name="revision"/>, or from a later one, or is it.</summary>
    public static bool IncludesVersion(SyncEnvelope envelope, Guid deviceId, int revision)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return (envelope.DeviceId == deviceId && envelope.Revision >= revision)
            || (envelope.Includes is { } includes && includes.TryGetValue(deviceId, out var included) && included >= revision);
    }

    /// <summary>
    /// Whether the file was made from the version this computer last shared or received, so that it can replace it without asking. A file
    /// from RC.16 or earlier says only which computer wrote it: it can follow that computer's own earlier version, and nothing else.
    /// </summary>
    public static bool IncludesHeldVersion(SyncEnvelope envelope, Guid localDeviceId, SyncEntityState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.SyncedRevision > 0
            ? IncludesVersion(envelope, localDeviceId, state.SyncedRevision)
            : state is { LastRemoteDeviceId: { } deviceId, LastRemoteRevision: { } revision and not UnknownRevision } && IncludesVersion(envelope, deviceId, revision);
    }

    /// <summary>
    /// Whether the file is from this computer, but not from what its database knows: the database was lost, or replaced by an older copy. It is
    /// then an unknown version like another computer's. A count of edits proves nothing here, they may all have been made since.
    /// </summary>
    /// <param name="localContentHash">The content held here now; null when there is none.</param>
    public static bool IsUnknownOwnVersion(SyncEnvelope envelope, Guid localDeviceId, SyncEntityState? state, string? localContentHash)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (envelope.DeviceId != localDeviceId)
        {
            return false;
        }

        return state switch
        {
            { SyncedRevision: > 0 } => envelope.Revision > state.SyncedRevision,
            { LastRemoteDeviceId: { } from, LastRemoteRevision: { } revision } when from == localDeviceId => envelope.Revision > revision,

            // Another computer's version is held. A file made from it is later; one that wasn't is this computer's earlier one, back in the
            // folder. RC.17 could send a version made from it without recording that; then nothing was edited since, and the number is one already counted.
            { LastRemoteDeviceId: { } from, LastRemoteRevision: { } revision } => IncludesVersion(envelope, from, revision)
                && (envelope.Revision > state.LocalRevision || !string.Equals(state.SyncedContentHash, localContentHash, StringComparison.Ordinal)),
            _ => true,
        };
    }

    /// <summary>Whether this computer knows the file: it sent it, or has already taken it in.</summary>
    public static bool IsTakenIn(SyncEnvelope envelope, Guid localDeviceId, SyncEntityState? state, string? localContentHash)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return (envelope.DeviceId == localDeviceId && !IsUnknownOwnVersion(envelope, localDeviceId, state, localContentHash))
            || (state is { LastRemoteDeviceId: { } deviceId, LastRemoteRevision: { } revision } && deviceId == envelope.DeviceId && envelope.Revision <= revision);
    }

    /// <summary>Gives a file about to be published its number, never one already used, and the versions it was made from.</summary>
    /// <param name="replaced">The file it replaces, when this computer has taken it in or the user has just decided about it.</param>
    /// <param name="reviewed">The version the user has just decided about.</param>
    /// <param name="alreadySeen">This computer's highest number that a file it has not taken in was made from. The new one must be higher, or the others ignore it as old.</param>
    public static SyncEnvelope Stamp(
        SyncEnvelope envelope, SyncEntityState? state, SyncEnvelope? replaced, (Guid DeviceId, int Revision)? reviewed = null, int alreadySeen = 0)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var includes = replaced?.Includes is { } earlier ? new Dictionary<Guid, int>(earlier) : [];
        Add(replaced?.DeviceId, replaced?.Revision);
        Add(state?.LastRemoteDeviceId, state?.LastRemoteRevision);
        Add(reviewed?.DeviceId, reviewed?.Revision);

        var used = Math.Max(alreadySeen, Math.Max(state?.SyncedRevision ?? 0, includes.GetValueOrDefault(envelope.DeviceId)));
        var revision = Math.Max(state?.LocalRevision ?? 1, used + 1);
        includes[envelope.DeviceId] = revision;
        return envelope with { Revision = revision, Includes = includes };

        void Add(Guid? deviceId, int? revision)
        {
            if (deviceId is { } id && id != Guid.Empty && revision is { } number)
            {
                includes[id] = Math.Max(number, includes.GetValueOrDefault(id));
            }
        }
    }

    /// <summary>
    /// The state after this computer took over another computer's version, or found that both already agree. The number moves on, so that
    /// the next edit here can't go out under one that was used before.
    /// </summary>
    public static SyncEntityState Received(
        SyncEntityState? state, SyncEntityType entityType, string entityId, Guid remoteDeviceId, int remoteRevision, string? contentHash, DateTimeOffset now) =>
        WithoutConflict(state ?? SyncEntityState.CreateNew(entityType, entityId, now)) with
        {
            LocalRevision = (state?.LocalRevision ?? 0) + 1,
            SyncedRevision = 0,
            SyncedContentHash = contentHash,
            LastRemoteDeviceId = remoteDeviceId,
            LastRemoteRevision = remoteRevision,
            UpdatedAtUtc = now,
        };

    public static SyncEntityState WithoutConflict(SyncEntityState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state with
        {
            ConflictState = SyncConflictState.None,
            ConflictRemoteDeviceId = null,
            ConflictRemoteRevision = null,
            ConflictRemoteContentHash = null,
            ConflictDetectedAtUtc = null,
        };
    }
}
