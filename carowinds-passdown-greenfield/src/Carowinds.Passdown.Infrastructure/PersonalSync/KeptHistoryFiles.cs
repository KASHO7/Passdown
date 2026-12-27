using System.Security.Cryptography;
using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <summary>
/// Files from the sync folder that a repair replaces and that may exist nowhere else. They lie unchanged in a local folder, never synced. The name
/// is the old file name and the checksum; it says where the file was found, never whose it is. There is no index: what counts is what is there.
/// Nothing is ever removed or replaced here, so a full folder means that a repair is refused.
/// </summary>
public sealed class KeptHistoryFiles(string directory, long limitBytes = KeptHistoryFiles.DefaultLimitBytes)
{
    /// <summary>Owner decision of 2026-12-27.</summary>
    public const long DefaultLimitBytes = 50L * 1024 * 1024;

    public static string DefaultPath { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "kept-history-files");

    internal IAtomicWriteFaults? Faults { get; init; }

    public long LimitBytes => limitBytes;

    public KeptHistoryFilesInfo GetInfo()
    {
        try
        {
            var files = List();
            return new KeptHistoryFilesInfo(directory, files.Count, files.Sum(file => file.Length), limitBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new KeptHistoryFilesInfo(directory, null, 0, limitBytes);
        }
    }

    /// <summary>True if exactly this content is here; the copy is read for that. Throws what reading the folder throws.</summary>
    public bool Has(string sha256) => List().Where(file => file.Name.Contains(sha256, StringComparison.OrdinalIgnoreCase)).Any(file => IsIntact(file.FullName, sha256));

    /// <summary>Null once the content is here and was read back; otherwise why it isn't.</summary>
    public async Task<HistoryRepairReason?> KeepAsync(string fileName, byte[] content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content));
        try
        {
            if (Has(sha256))
            {
                return null;
            }

            var files = List();
            if (files.Sum(file => file.Length) + content.Length > limitBytes)
            {
                return HistoryRepairReason.NoRoom;
            }

            // A copy with this name that isn't intact stays; the good one gets a name of its own.
            var names = files.Select(file => file.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var (stem, ending) = ($"{Path.GetFileNameWithoutExtension(fileName)} {sha256}", Path.GetExtension(fileName));
            var name = stem + ending;
            for (var number = 2; names.Contains(name); number++)
            {
                name = $"{stem} ({number}){ending}";
            }

            var path = Path.Combine(directory, name);
            await AtomicFileWriter.WriteAsync(path, content, Faults, cancellationToken, overwrite: false, readBack: true).ConfigureAwait(false);
            return IsIntact(path, sha256) ? null : HistoryRepairReason.CouldNotKeep;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return HistoryRepairReason.CouldNotKeep;
        }
    }

    private List<FileInfo> List()
    {
        try
        {
            return new DirectoryInfo(directory).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 }).ToList();
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    private static bool IsIntact(string path, string sha256)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Convert.ToHexStringLower(SHA256.HashData(stream)) == sha256;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
