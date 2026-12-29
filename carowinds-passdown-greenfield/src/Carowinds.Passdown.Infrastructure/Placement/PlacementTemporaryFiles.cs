using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D4A: removes what a write that was cut off left beside a Placement file. It may hold names. A file goes only with proof: its
/// name is exactly one <see cref="AtomicFileWriter"/> gives a file the caller names, the caller holds the lock every writer of that file
/// takes, and nobody has it open. Its age is never the reason. Without proof it stays. Never looks into folders below, never follows a
/// link, and never throws: a leftover is no reason to fail a save.
/// </summary>
internal static class PlacementTemporaryFiles
{
    /// <summary>The leftovers beside the files <paramref name="isOurs"/> accepts.</summary>
    public static IReadOnlyList<string> Find(string directory, Func<string, bool> isOurs)
    {
        try
        {
            return new DirectoryInfo(directory) is { Exists: true, LinkTarget: null } folder
                ? [.. folder.EnumerateFiles("*" + AtomicFileWriter.TempMarker + "*")
                    .Where(f => AtomicFileWriter.TryParseTempFileName(f.Name, out var final) && isOurs(final) && f.LinkTarget is null).Select(f => f.FullName)]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Removes each one nobody has open; returns how many stayed. The caller holds the writers' lock.</summary>
    public static int Remove(IEnumerable<string> found, ILogger? logger = null)
    {
        var stayed = 0;
        string? reason = null;
        foreach (var path in found)
        {
            try
            {
                if (new FileInfo(path) is { Exists: true, LinkTarget: null })
                {
                    // One step: opening it alone is the proof, and closing it removes it.
                    using var alone = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
                }
            }
            catch (FileNotFoundException)
            {
                // Finished or removed meanwhile.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                stayed++;
                reason = ex.GetType().Name;
            }
        }

        if (stayed > 0)
        {
            logger?.LogWarning("Placement: {Count} temporary file(s) of an earlier write could not be removed ({ExceptionType}); nothing else is affected.", stayed, reason);
        }

        return stayed;
    }
}

/// <summary>
/// The leftovers beside one local Placement file, looked for when the app first reads it and removed once per run, with a later save. A
/// version without the writers' lock (RC.16 and earlier) could be between closing a finished file and putting it in place, which takes
/// far less than <see cref="Settle"/>; so only a file that was there at both times goes.
/// </summary>
internal sealed class PlacementTemporaryFileCleanup(string path, ILogger? logger, TimeProvider? time = null)
{
    internal static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private IReadOnlyList<string>? _found;
    private long _lookedAt;

    public void Look()
    {
        if (_found is null)
        {
            _lookedAt = _time.GetTimestamp();
            var name = Path.GetFileName(path);
            _found = PlacementTemporaryFiles.Find(Path.GetDirectoryName(Path.GetFullPath(path))!, final => final == name);
        }
    }

    /// <summary>The caller holds the file's lock and has finished its save.</summary>
    public void Remove()
    {
        if (_found is { Count: > 0 } found && _time.GetElapsedTime(_lookedAt) >= Settle)
        {
            _found = []; // tried once per run, whatever comes of it
            PlacementTemporaryFiles.Remove(found, logger);
        }
    }
}
