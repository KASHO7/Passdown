using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D3: whether a folder is the one the user confirmed. The folder's identity is the one Personal Sync already keeps in its
/// manifest (approved Phase 43C design §13); Placement only reads it. What was confirmed is in this computer's own state, so no file that
/// several computers write decides anything alone: where the identity or the place differs, this computer's own latest publications (random
/// reference, known hashes) must be there too. In doubt the answer is "ask", never "the same". Only reads; never throws for a file problem.
/// <para>Phase 43D3A, evidence for a folder that was moved: the same identity; every latest publication of this computer is there; and the
/// old place can be looked at and has no such entry any more. If the old place can't be looked at, or has something else, a copy can't be
/// told from the moved folder, so the user confirms.</para>
/// </summary>
internal static class PlacementSyncDestinations
{
    public static async Task<PlacementSyncDestination> LookAsync(string folder, PlacementSyncState? state, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var joined = state is { IsJoined: true } ? state.Destination : null;
        PlacementSyncDestination Is(PlacementSyncDestinationStatus status, Guid? space = null) => new(status, space, folder);
        try
        {
            if (!Directory.Exists(folder))
            {
                return Is(PlacementSyncDestinationStatus.Unavailable);
            }

            var (status, space) = await ReadIdentityAsync(folder, cancellationToken).ConfigureAwait(false);
            if (status is not null)
            {
                return Is(status.Value);
            }

            if (space is null && !SyncManifestService.IsEmptySyncFolder(folder, besidesManifest: true))
            {
                return Is(PlacementSyncDestinationStatus.Unreadable); // in use, so it has an identity that isn't here (yet)
            }

            var hasPlacements = HasPlacements(folder);
            if (joined is null)
            {
                return Is(state is { IsJoined: true } ? PlacementSyncDestinationStatus.Different
                    : hasPlacements ? PlacementSyncDestinationStatus.HasPlacements : PlacementSyncDestinationStatus.Empty, space);
            }

            var isSamePath = IsSamePath(folder, joined.Folder);
            if (space is null)
            {
                return Is(isSamePath ? PlacementSyncDestinationStatus.Reset : PlacementSyncDestinationStatus.Different);
            }

            if (isSamePath && space == joined.Space)
            {
                return Is(joined.IsFinished && !hasPlacements ? PlacementSyncDestinationStatus.Reset : PlacementSyncDestinationStatus.Confirmed, space);
            }

            var hasOwn = await HasOwnPublicationAsync(folder, state!, cancellationToken).ConfigureAwait(false);
            if (isSamePath)
            {
                // Two computers that started the folder at the same moment each wrote an identity; the cloud service kept one.
                return Is(hasOwn ? PlacementSyncDestinationStatus.Confirmed : PlacementSyncDestinationStatus.Different, space);
            }

            if (space != joined.Space)
            {
                return Is(PlacementSyncDestinationStatus.Different, space);
            }

            return Is(await OriginalAsync(joined.Folder, joined.Space, cancellationToken).ConfigureAwait(false) switch
            {
                Original.StillThere => PlacementSyncDestinationStatus.Copy,
                Original.Gone when hasOwn => PlacementSyncDestinationStatus.Confirmed,
                _ => PlacementSyncDestinationStatus.Unverified,
            }, space);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Is(PlacementSyncDestinationStatus.Unavailable);
        }
    }

    private static async Task<(PlacementSyncDestinationStatus? Problem, Guid? Space)> ReadIdentityAsync(string folder, CancellationToken cancellationToken)
    {
        var read = await SyncFileReader.ReadJsonAsync<SyncManifest>(
            SyncPathService.GetManifestFilePath(folder),
            SyncManifestSerializer.Options,
            manifest => manifest.SyncSchemaVersion <= SyncManifestSerializer.CurrentSyncSchemaVersion,
            cancellationToken).ConfigureAwait(false);
        return read.Status switch
        {
            SyncFileReadStatus.Missing => (null, null),
            SyncFileReadStatus.Success when read.Value!.Product != SyncManifest.ProductName || read.Value.SyncSchemaVersion < 1 => (PlacementSyncDestinationStatus.Unreadable, null),
            SyncFileReadStatus.Success => (null, read.Value!.SyncSpaceId == Guid.Empty ? null : read.Value.SyncSpaceId),
            SyncFileReadStatus.Malformed => (PlacementSyncDestinationStatus.Unreadable, null),
            SyncFileReadStatus.UnsupportedVersion => (PlacementSyncDestinationStatus.UpdateNeeded, null),
            _ => (PlacementSyncDestinationStatus.Unavailable, null),
        };
    }

    private static IEnumerable<DirectoryInfo> Computers(string folder)
    {
        var root = new DirectoryInfo(SyncPathService.GetAdmissionsPlacementDirectoryPath(folder));
        return root.Exists ? root.EnumerateDirectories().Where(d => PlacementSyncFileFormat.IsComputer(d.Name) && d.LinkTarget is null) : [];
    }

    private static bool HasPlacements(string folder) => Computers(folder).Any(d => d.EnumerateFiles("*.json").Any());

    /// <summary>Whether every file this computer published last is there, exactly. An older copy of the folder, or one that is still arriving, is not enough.</summary>
    private static async Task<bool> HasOwnPublicationAsync(string folder, PlacementSyncState state, CancellationToken cancellationToken)
    {
        var own = Computers(folder).FirstOrDefault(d => d.Name == state.Computer);
        if (own is null || state.Published.Count == 0)
        {
            return false;
        }

        foreach (var (part, publications) in state.Published)
        {
            var file = new FileInfo(Path.Combine(own.FullName, part + ".json"));
            if (!file.Exists || file.Length > PlacementSyncFileFormat.MaxFileBytes)
            {
                return false;
            }

            using var reader = new StreamReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            if (PlacementSyncFileFormat.PublicationOf(await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false)) != publications[^1].Hash)
            {
                return false;
            }
        }

        return true;
    }

    private enum Original
    {
        StillThere,
        Gone,

        /// <summary>Can't be looked at, or there is something else in its place.</summary>
        Unknown,
    }

    private static async Task<Original> OriginalAsync(string folder, Guid space, CancellationToken cancellationToken)
    {
        if ((await ReadIdentityAsync(folder, cancellationToken).ConfigureAwait(false)).Space == space)
        {
            return Original.StillThere;
        }

        try
        {
            // "Doesn't exist" is also the answer for a folder this user may not look at, so the folder above must list it as gone.
            var path = Normal(folder);
            return Path.GetDirectoryName(path) is { Length: > 0 } above && Directory.Exists(above)
                && !Directory.EnumerateFileSystemEntries(above).Any(e => string.Equals(Path.GetFileName(e), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
                ? Original.Gone : Original.Unknown;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Original.Unknown;
        }
    }

    private static bool IsSamePath(string one, string other) => string.Equals(Normal(one), Normal(other), StringComparison.OrdinalIgnoreCase);

    /// <summary>The full path with links followed, so two names of one folder are one folder.</summary>
    private static string Normal(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        try
        {
            for (var (rest, below) = (full, string.Empty); rest is { Length: > 0 }; (rest, below) = (Path.GetDirectoryName(rest), Path.Combine(Path.GetFileName(rest) ?? string.Empty, below)))
            {
                if (Directory.Exists(rest) && Directory.ResolveLinkTarget(rest, returnFinalTarget: true) is { } target)
                {
                    return Normal(Path.Combine(target.FullName, below));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Can't be followed: then it is only the same as itself.
        }

        return full;
    }
}
