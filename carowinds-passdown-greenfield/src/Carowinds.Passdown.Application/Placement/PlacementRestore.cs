namespace Carowinds.Passdown.Application.Placement;

public enum PlacementRestoreState
{
    None,

    /// <summary>A restore did not run to the end: some Placement files may be from the backup and some from before.</summary>
    Unfinished,

    /// <summary>The same, and which backup it was can't be told any more: one must be chosen again.</summary>
    UnfinishedUnknown,
}

public enum PlacementRestoreStatus
{
    Restored,
    Busy,

    /// <summary>The chosen backup is incomplete, changed or gone. Nothing was changed.</summary>
    BackupUnusable,

    /// <summary>What is there now could not be backed up first. Nothing was changed.</summary>
    BackupFailed,

    /// <summary>This computer's record of earlier passes can't be opened. Nothing was changed.</summary>
    StateUnreadable,

    /// <summary>Not every file could be written. Finishing goes on from there.</summary>
    Interrupted,

    /// <summary>Placement was changed after the restore was interrupted. Going on would lose that; starting again keeps it in a backup.</summary>
    ChangedMeanwhile,

    /// <summary>There is no unfinished restore.</summary>
    NothingToFinish,

    /// <summary>Phase 43D4A: without a usable backup, the user kept what is there, which was found to be one complete saved state.</summary>
    CurrentKept,
}

/// <summary>
/// Phase 43D3A: whether the local Placement files are whole. A restore replaces three files; until it is finished they may not belong
/// together, so nothing may present them as complete, compare or share them. Everything that uses Placement asks here. It has nothing to
/// do with whether Placement is synchronized.
/// </summary>
public interface IPlacementRestoreRecovery
{
    /// <summary>Cheap enough to ask before every load. Never throws; in doubt a restore counts as unfinished.</summary>
    PlacementRestoreState Check();

    /// <summary>Finishes the restore the user started. It never replaces something saved since the interruption, unless <paramref name="startAgain"/>, and then that is backed up first.</summary>
    Task<PlacementRestoreStatus> FinishAsync(bool startAgain = false, CancellationToken cancellationToken = default);
}
