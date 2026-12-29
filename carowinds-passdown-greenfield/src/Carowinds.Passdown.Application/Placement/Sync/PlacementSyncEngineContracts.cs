namespace Carowinds.Passdown.Application.Placement.Sync;

public enum PlacementSyncStatus
{
    /// <summary>The pass ran to the end. Published means written to the folder on this computer, not that any other computer has it.</summary>
    Completed,

    /// <summary>The first comparison has not been confirmed (or must be again). Nothing was read into, or out of, the local files.</summary>
    NotJoined,

    /// <summary>The comparison that was confirmed no longer matches what is there; compare again.</summary>
    ComparisonChanged,

    /// <summary>Another pass is running, possibly in another copy of the app.</summary>
    Busy,
    FolderUnavailable,

    /// <summary>A local Placement file can't be read. It is never published as, or replaced by, nothing.</summary>
    LocalFileUnreadable,

    /// <summary>A local Placement file that was there is gone. Not taken for clearing; the user must say what to do.</summary>
    LocalFileMissing,

    /// <summary>This computer's own record of earlier passes can't be opened now, or is from a newer version of the app.</summary>
    StateUnreadable,

    /// <summary>This computer's reference was also used by a copy or an older state of it. It now has a new reference and must compare again.</summary>
    NewReference,

    /// <summary>This computer's own files in the folder are from a newer version of the app; they are not replaced.</summary>
    UpdateNeeded,

    /// <summary>One pass would clear or replace names on many dates. Nothing was done; the user must confirm with the token.</summary>
    ManyDates,

    /// <summary>Something could not be written. The next pass finishes it.</summary>
    Interrupted,

    /// <summary>Phase 43D3: this is not the folder that was confirmed. Nothing was done; compare and confirm.</summary>
    OtherFolder,

    /// <summary>Phase 43D3: the folder's identity file can't be understood now. It is left as it is.</summary>
    FolderUnreadable,

    /// <summary>Phase 43D3: the backup (or this computer's own record) could not be saved and checked, so nothing was changed.</summary>
    BackupFailed,

    /// <summary>Phase 43D3: a restore must be finished first.</summary>
    RestoreUnfinished,

    /// <summary>Phase 43D4A: combined as confirmed, but the choice to stay on could not be saved, so synchronization is not on.</summary>
    SettingNotSaved,
}

/// <summary>A file of the sync folder that was not used. Never holds names.</summary>
public sealed record PlacementSyncSkippedFile(string Computer, string File, PlacementSyncFileStatus Status);

/// <summary>Phase 43D3A: one of this computer's own files that could not be written now. It is still intended, and a later pass writes it. Never holds names.</summary>
/// <param name="Part">A month, or the setup.</param>
/// <param name="Error">The system's error for the ordinary replace; null when the file could not even be read.</param>
/// <param name="IsSecondWayTried">Whether the replace that allows readers was asked for too (Windows only, and only where the first error is one it can help with).</param>
/// <param name="SecondError">Its error.</param>
public sealed record PlacementSyncBlockedFile(string Part, int? Error, bool IsSecondWayTried, int? SecondError);

/// <param name="Status">How the pass ended.</param>
/// <param name="LocalEdits">Fields changed here since the last pass.</param>
/// <param name="Received">Fields written into the local files.</param>
/// <param name="Published">Files written to the folder.</param>
/// <param name="Waiting">Received values that wait for their location or person.</param>
/// <param name="Held">Received values that wait for an unsaved local entry.</param>
/// <param name="Conflicts">Open conflicts.</param>
/// <param name="ChangedFields">The fields written locally, so an open screen can refresh just those.</param>
/// <param name="Skipped">Files that could not be used.</param>
/// <param name="ManyDatesToken">With <see cref="PlacementSyncStatus.ManyDates"/>: pass it back to confirm exactly this change.</param>
public sealed record PlacementSyncPassResult(
    PlacementSyncStatus Status,
    int LocalEdits = 0,
    int Received = 0,
    int Published = 0,
    int Waiting = 0,
    int Held = 0,
    int Conflicts = 0,
    IReadOnlyList<string>? ChangedFields = null,
    IReadOnlyList<PlacementSyncSkippedFile>? Skipped = null,
    string? ManyDatesToken = null)
{
    public IReadOnlyList<string> ChangedFields { get; init; } = ChangedFields ?? [];

    public IReadOnlyList<PlacementSyncSkippedFile> Skipped { get; init; } = Skipped ?? [];

    /// <summary>Never empty when a file that must be published was not, and then the status is never <see cref="PlacementSyncStatus.Completed"/>.</summary>
    public IReadOnlyList<PlacementSyncBlockedFile> Blocked { get; init; } = [];

    /// <summary>Phase 43D4A: stays the same while exactly the same choices are open, and says nothing about them. Empty with no conflict.</summary>
    public string ConflictsToken { get; init; } = string.Empty;

    public static PlacementSyncPassResult WithConflicts(PlacementSyncStatus status, IReadOnlyList<PlacementSyncConflict> conflicts)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        return new PlacementSyncPassResult(status, Conflicts: conflicts.Count) { ConflictsToken = TokenOf(conflicts) };
    }

    private static string TokenOf(IReadOnlyList<PlacementSyncConflict> conflicts) => conflicts.Count == 0 ? string.Empty
        : Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', conflicts.Select(c => c.Id + ' ' + c.Token)))));
}

/// <summary>Phase 43D3A: two different locations (by their shared ids) with the same name, or the user's confirmation that they are one place.</summary>
public sealed record PlacementSyncSamePlace(string One, string Other, string Name);

/// <summary>
/// Phase 43D2B (approved design §8): what joining the folder would do. Only a comparison: making it changes nothing anywhere. May hold
/// names: never log it.
/// </summary>
/// <param name="Token">Identifies exactly what was compared.</param>
/// <param name="Equal">Fields that are the same on both sides.</param>
/// <param name="OnlyHere">Fields that would be added to the folder.</param>
/// <param name="OnlyThere">Fields that would be added here.</param>
/// <param name="DatesOnlyHere">Dates with a placement only here.</param>
/// <param name="DatesOnlyThere">Dates with a placement only in the folder.</param>
/// <param name="NamesAddedToExistingDates">Blank fields on dates that have a placement here which would receive a name: older files can't say whether a blank was cleared or never filled.</param>
/// <param name="Conflicts">Differences to decide. <b>Decide later</b> leaves them as ordinary open conflicts.</param>
/// <param name="SamePlaces">Different locations with one name that could be one place, each with what combining them would do.</param>
/// <param name="Skipped">Files in the folder that could not be used.</param>
public sealed record PlacementSyncComparison(
    string Token,
    int Equal,
    int OnlyHere,
    int OnlyThere,
    int DatesOnlyHere,
    int DatesOnlyThere,
    int NamesAddedToExistingDates,
    IReadOnlyList<PlacementSyncConflict> Conflicts,
    IReadOnlyList<PlacementSyncPlaceMerge> SamePlaces,
    IReadOnlyList<PlacementSyncSkippedFile> Skipped)
{
    /// <summary>Phase 43D3: what each side has.</summary>
    public PlacementSyncAmounts Here { get; init; } = PlacementSyncAmounts.None;

    public PlacementSyncAmounts There { get; init; } = PlacementSyncAmounts.None;

    /// <summary>The fields of <see cref="OnlyThere"/> that need no decision.</summary>
    public IReadOnlyList<PlacementSyncAddition> AddedHere { get; init; } = [];

    /// <summary>The fields of <see cref="OnlyHere"/> that need no decision.</summary>
    public IReadOnlyList<PlacementSyncAddition> AddedThere { get; init; } = [];

    /// <summary>Received values that would wait for a location or person that isn't there yet.</summary>
    public int Waiting { get; init; }

    /// <summary>Fields with an entry that isn't saved here. They are not published, and nothing received replaces them.</summary>
    public int Unsaved { get; init; }

    /// <summary>Local values that can't be shared as they are. They stay on this computer.</summary>
    public int NotShared { get; init; }

    public PlacementSyncLabels? Labels { get; init; }
}

/// <summary>The comparison, or why there is none.</summary>
public sealed record PlacementSyncComparisonResult(PlacementSyncStatus Status, PlacementSyncComparison? Comparison = null);

public sealed record PlacementSyncDecisionResult(PlacementSyncDecisionStatus Status, PlacementSyncPassResult? Pass = null);

/// <summary>
/// Phase 43D2B: the fields someone is entering right now and that are not saved: being typed, refused by a failed save, or waiting for a
/// decision. A received value for one of them is kept but not written until it is released. The Placement screen provides this (<see cref="PlacementOpenEntries"/>).
/// </summary>
public interface IPlacementSyncPendingEntries
{
    IReadOnlyCollection<(DateOnly Date, PlacementField Field)> Current { get; }
}

/// <summary>
/// Phase 43D2B (approved Phase 43C design): exchanges Admissions Placement with other computers through files in a folder.
/// The app reaches it only through <see cref="IPlacementSyncCoordinator"/>, which does nothing until the user compared, confirmed and
/// so turned Placement Sync on (Phase 43D4).
/// </summary>
public interface IPlacementSyncEngine
{
    /// <summary>Compares this computer with the folder. Changes nothing anywhere.</summary>
    Task<PlacementSyncComparisonResult> CompareAsync(string folder, CancellationToken cancellationToken = default);

    /// <summary>
    /// The user confirmed the comparison with this token: joins and runs the first pass. <paramref name="samePlaces"/> are the proposals of
    /// the comparison the user accepted as one location. The caller must have made a backup first.
    /// </summary>
    Task<PlacementSyncPassResult> JoinAsync(string folder, string comparisonToken, IReadOnlyCollection<PlacementSyncSamePlace>? samePlaces = null, CancellationToken cancellationToken = default);

    /// <summary>One pass: local edits, other computers' files, local files, then this computer's files. Safe to repeat, and to stop anywhere.</summary>
    Task<PlacementSyncPassResult> SyncAsync(string folder, string? confirmedManyDates = null, CancellationToken cancellationToken = default);

    /// <summary>Every open conflict as of the last pass, or null when the records can't be read now.</summary>
    Task<IReadOnlyList<PlacementSyncConflict>?> GetConflictsAsync(CancellationToken cancellationToken = default);

    /// <summary>The user was shown these conflicts (id and token): a new value typed in such a field then settles it.</summary>
    Task<bool> MarkShownAsync(IReadOnlyCollection<(string Id, string Token)> conflicts, CancellationToken cancellationToken = default);

    /// <summary>Records the user's decision, writes it locally and publishes it. A decision on choices that changed meanwhile is refused.</summary>
    Task<PlacementSyncDecisionResult> DecideAsync(string folder, string conflictId, string token, PlacementSyncDecision decision, CancellationToken cancellationToken = default);
}
