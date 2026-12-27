using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>What <c>manifest.json</c> says about a sync folder (Phase 16B §12).</summary>
public enum SyncManifestOutcome
{
    /// <summary>A valid manifest with an identity.</summary>
    Ready,

    Missing,

    /// <summary>A valid manifest from before folders had an identity (Phase 16F §20).</summary>
    WithoutIdentity,

    /// <summary>manifest.json exists but isn't a manifest.</summary>
    Malformed,

    /// <summary>manifest.json declares a <see cref="SyncManifest.SyncSchemaVersion"/> newer than this app understands.</summary>
    UnsupportedVersion,

    /// <summary>The folder could not be read or written right now (a transient I/O condition, not a corrupt file).</summary>
    Unavailable,
}

/// <param name="SyncSpaceId">The folder's identity; only with <see cref="SyncManifestOutcome.Ready"/>.</param>
public sealed record SyncManifestResult(SyncManifestOutcome Outcome, string? Message = null, Guid? SyncSpaceId = null);

/// <summary>
/// Reads and writes <c>manifest.json</c>, the file that identifies a folder as a Carowinds Passdown sync folder (Phase 16B §12). Reading never
/// writes. Whether a folder may get an identity is the caller's decision (<see cref="PersonalSyncSettingsService"/>): a missing file alone
/// doesn't make a folder new.
/// </summary>
public static class SyncManifestService
{
    /// <summary>
    /// Phase 43S3: Personal Sync and Placement Sync can both be the first to use a folder. One at a time, so that the second takes over
    /// the first one's identity; replacing it would make the folder look like a different one to whoever had read it.
    /// </summary>
    private static readonly SemaphoreSlim Turn = new(1, 1);

    public static async Task<SyncManifestResult> ReadAsync(string selectedRootPath, CancellationToken cancellationToken = default) =>
        (await ReadFileAsync(SyncPathService.GetManifestFilePath(selectedRootPath), cancellationToken).ConfigureAwait(false)).Result;

    /// <summary>
    /// Writes an identity where there is none. Looks again right before: a valid manifest, or one of a newer app, is never replaced but returned.
    /// </summary>
    /// <param name="keepDamaged">
    /// Only for writing back a known identity: keeps a copy of the damaged file at this path before it is replaced. Without it a damaged file
    /// stays, and so does one without an identity beside other data.
    /// </param>
    public static async Task<SyncManifestResult> WriteIdentityAsync(
        string selectedRootPath, Guid identity, DateTimeOffset nowUtc, Func<string, Task>? keepDamaged = null, CancellationToken cancellationToken = default)
    {
        var path = SyncPathService.GetManifestFilePath(selectedRootPath);
        await Turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (found, manifest) = await ReadFileAsync(path, cancellationToken).ConfigureAwait(false);
            switch (found.Outcome)
            {
                case SyncManifestOutcome.Missing:
                    await AtomicFileWriter.WriteNewTextAsync(path, New(), cancellationToken).ConfigureAwait(false);
                    break;

                case SyncManifestOutcome.WithoutIdentity when keepDamaged is not null || IsEmptySyncFolder(selectedRootPath, besidesManifest: true):
                    await AtomicFileWriter.WriteTextAsync(path, SyncManifestSerializer.Serialize(manifest! with { SyncSpaceId = identity }), cancellationToken).ConfigureAwait(false);
                    break;

                case SyncManifestOutcome.Malformed when keepDamaged is not null:
                    var before = Stamp();
                    await keepDamaged(path).ConfigureAwait(false);
                    var (again, _) = await ReadFileAsync(path, cancellationToken).ConfigureAwait(false);
                    if (again.Outcome != SyncManifestOutcome.Malformed || Stamp() != before)
                    {
                        return again;
                    }

                    await AtomicFileWriter.WriteTextAsync(path, New(), cancellationToken).ConfigureAwait(false);
                    break;

                default:
                    return found;
            }

            return new SyncManifestResult(SyncManifestOutcome.Ready, SyncSpaceId: identity);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SyncManifestResult(SyncManifestOutcome.Unavailable, ex.Message);
        }
        finally
        {
            Turn.Release();
        }

        string New() => SyncManifestSerializer.Serialize(new SyncManifest(SyncManifestSerializer.CurrentSyncSchemaVersion, SyncManifest.ProductName, nowUtc, identity));

        (long, DateTime) Stamp() => new FileInfo(path) is { Exists: true } file ? (file.Length, file.LastWriteTimeUtc) : default;
    }

    /// <summary>
    /// Whether nothing at all is in the app's folder yet. Any file or subfolder, also one this version doesn't know, shows that the folder is in use.
    /// Throws when it can't be listed.
    /// </summary>
    /// <param name="besidesManifest">Whether nothing but <c>manifest.json</c> is in it.</param>
    public static bool IsEmptySyncFolder(string selectedRootPath, bool besidesManifest = false)
    {
        var folder = SyncPathService.GetSyncFolderPath(selectedRootPath);
        var manifest = Path.GetFileName(SyncPathService.GetManifestFilePath(selectedRootPath));
        return !Directory.Exists(folder)
            || Directory.EnumerateFileSystemEntries(folder).Select(entry => Path.GetFileName(entry)!).All(name =>
                name.StartsWith(".sync-probe-", StringComparison.Ordinal) // the folder check of this or another computer
                || (AtomicFileWriter.TryParseTempFileName(name, out var final) && final == manifest)
                || (besidesManifest && name == manifest)
                || name is "desktop.ini" or "Thumbs.db" or ".DS_Store");
    }

    private static async Task<(SyncManifestResult Result, SyncManifest? Manifest)> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        var read = await SyncFileReader.ReadJsonAsync<SyncManifest>(
            path, SyncManifestSerializer.Options, manifest => manifest.SyncSchemaVersion <= SyncManifestSerializer.CurrentSyncSchemaVersion, cancellationToken).ConfigureAwait(false);
        return (read.Status switch
        {
            SyncFileReadStatus.Success when read.Value!.SyncSpaceId != Guid.Empty => new SyncManifestResult(SyncManifestOutcome.Ready, SyncSpaceId: read.Value.SyncSpaceId),
            SyncFileReadStatus.Success when read.Value!.Product == SyncManifest.ProductName => new SyncManifestResult(SyncManifestOutcome.WithoutIdentity),
            SyncFileReadStatus.Success or SyncFileReadStatus.Malformed => new SyncManifestResult(SyncManifestOutcome.Malformed),
            SyncFileReadStatus.Missing => new SyncManifestResult(SyncManifestOutcome.Missing),
            SyncFileReadStatus.UnsupportedVersion => new SyncManifestResult(SyncManifestOutcome.UnsupportedVersion, "This sync folder was set up by a newer version of the app. Update the app on this computer."),
            _ => new SyncManifestResult(SyncManifestOutcome.Unavailable, read.ErrorMessage ?? "The sync folder is not available right now."),
        }, read.Value);
    }
}
