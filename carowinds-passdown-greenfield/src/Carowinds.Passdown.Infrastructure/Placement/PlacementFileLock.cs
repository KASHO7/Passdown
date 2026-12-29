namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D2A: the writer rule for the local Placement files. Whoever changes one holds its lock file (opened with
/// <see cref="FileShare.None"/>, as <see cref="PersonalSync.PersonalSyncProcessLock"/> does) for the few milliseconds of one
/// read-change-write, so two running copies of the app using the same data folder take turns. The operating system frees the
/// lock when a process ends in any way, so nothing can stay locked. Lock files are empty and live in a <c>locks</c> folder
/// beside the data; another data folder has its own. A version of the app without this rule (RC.16 and earlier) does not take turns.
/// </summary>
internal static class PlacementFileLock
{
    /// <summary>Longest wait of a save. Kept well under the five seconds closing the app may wait for saves.</summary>
    internal static readonly TimeSpan WriteWait = TimeSpan.FromSeconds(1.5);

    /// <summary>Longest wait of a read, which then goes ahead: files are replaced whole, so a read never sees half a save.</summary>
    internal static readonly TimeSpan ReadWait = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(15);

    public static string PathFor(string filePath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(filePath))!, "locks", Path.GetFileName(filePath) + ".lock");

    public static FileStream? TryAcquire(string filePath)
    {
        try
        {
            var path = PathFor(filePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // held elsewhere, or the folder can't be written
        }
    }

    /// <summary>The held lock, or null when it could not be had within <paramref name="wait"/>.</summary>
    public static async Task<FileStream?> AcquireAsync(string filePath, TimeSpan wait, CancellationToken cancellationToken)
    {
        var started = TimeProvider.System.GetTimestamp();
        while (true)
        {
            if (TryAcquire(filePath) is { } held)
            {
                return held;
            }

            if (TimeProvider.System.GetElapsedTime(started) >= wait)
            {
                return null;
            }

            await Task.Delay(Poll, cancellationToken).ConfigureAwait(false);
        }
    }
}
