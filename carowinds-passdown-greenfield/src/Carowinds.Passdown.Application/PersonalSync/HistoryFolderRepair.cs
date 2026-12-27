namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>What sending one file again does to the sync folder.</summary>
public enum HistoryRepairAction
{
    /// <summary>The file isn't there.</summary>
    Add,

    /// <summary>The file there is empty, or exactly the beginning of the original: nothing can be lost.</summary>
    Replace,

    /// <summary>The file there may be the only copy of something. It is made safe on this computer first.</summary>
    KeepThenReplace,
}

/// <summary>Why a record isn't sent again.</summary>
public enum HistoryRepairReason
{
    /// <summary>Sync is off or paused, or another folder was chosen.</summary>
    FolderNotUsable,

    /// <summary>A check or another repair is running on this computer.</summary>
    Busy,

    /// <summary>No stored result of a check of this folder.</summary>
    NotChecked,
    OtherComputer,

    /// <summary>A valid version that isn't this computer's record is or was in this place.</summary>
    OtherVersion,
    NewerFormat,
    OriginalNotHere,

    /// <summary>The original stored here doesn't match its own checksums.</summary>
    OriginalDamaged,

    /// <summary>Recorded as not sent, so this is the sync's to do.</summary>
    NotSentYet,
    CloudOnly,
    Unreadable,
    TooLarge,

    /// <summary>Not what the last check, or the page the user confirmed, showed.</summary>
    Changed,
    AlreadyRight,

    /// <summary>The folder for kept files has no room left.</summary>
    NoRoom,
    CouldNotKeep,
    CouldNotWrite,

    /// <summary>Written, but reading it back didn't show the original.</summary>
    NotVerified,
}

/// <param name="Sha256">Of the file in the sync folder as it was read; null when it isn't there.</param>
public sealed record HistoryRepairFile(string Name, HistoryRepairAction Action, string? Sha256, long Size);

/// <summary>One finalized record. Its name is that of both files without the ending.</summary>
/// <param name="Files">What would be written, the PDF first. Empty with a <paramref name="Reason"/>.</param>
/// <param name="Computer">The other computer the record is from.</param>
public sealed record HistoryRepairItem(string Name, DateOnly Date, IReadOnlyList<HistoryRepairFile> Files, HistoryRepairReason? Reason = null, Guid? Computer = null)
{
    public bool IsPossible => Reason is null;

    public bool IsSameAs(HistoryRepairItem other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Name == other.Name && Reason == other.Reason && Files.SequenceEqual(other.Files);
    }
}

/// <summary>What the user is shown before anything happens, and exactly what a confirmation is about.</summary>
/// <param name="Reason">Why nothing at all can be sent again now.</param>
public sealed record HistoryRepairPlan(string? Folder, Guid SyncSpaceId, IReadOnlyList<HistoryRepairItem> Items, HistoryRepairReason? Reason = null);

public enum HistoryRepairOutcome
{
    /// <summary>Written, read back and found right.</summary>
    Repaired,

    /// <summary>Nothing was written to the sync folder.</summary>
    Refused,

    /// <summary>Writing began and didn't end well. What had to be kept was kept before.</summary>
    Failed,
}

/// <param name="Written">The files that were written and verified, also when a later one failed.</param>
/// <param name="KeptCount">Files put into the folder for kept files, or found there already.</param>
public sealed record HistoryRepairResult(HistoryRepairItem Item, HistoryRepairOutcome Outcome, HistoryRepairReason? Reason, IReadOnlyList<string> Written, int KeptCount);

/// <summary>The local folder with files that were in the way of a repair. The app never removes anything from it.</summary>
/// <param name="FileCount">Null when the folder can't be read.</param>
public sealed record KeptHistoryFilesInfo(string Folder, int? FileCount, long Bytes, long LimitBytes);

/// <summary>
/// Sends finalized records of this computer to the sync folder again, only when the user confirms it (docs/finalized-history-preservation.md, Stage 3B).
/// It changes neither History nor what the sync has noted.
/// </summary>
public interface IHistoryFolderRepairService
{
    /// <summary>Reads what is in the folder now and says what would happen. Writes nothing and never throws, except when cancelled.</summary>
    /// <param name="date">Null for every date with a counted problem.</param>
    Task<HistoryRepairPlan> PreviewAsync(DateOnly? date, CancellationToken cancellationToken = default);

    /// <summary>Does what <paramref name="confirmed"/> says, one record after the other. A record whose files are no longer as shown is left alone.</summary>
    Task<IReadOnlyList<HistoryRepairResult>> RepairAsync(HistoryRepairPlan confirmed, CancellationToken cancellationToken = default);

    Task<KeptHistoryFilesInfo> GetKeptFilesAsync(CancellationToken cancellationToken = default);
}
