namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>Phase 43D3: what the chosen folder is, compared with the one that was confirmed before.</summary>
public enum PlacementSyncDestinationStatus
{
    /// <summary>The folder is there and has no Placement data of any computer. Nothing was confirmed before.</summary>
    Empty,

    /// <summary>The folder has Placement data. Nothing was confirmed before.</summary>
    HasPlacements,

    /// <summary>The folder that was confirmed, also after it was moved. Ordinary passes may go on.</summary>
    Confirmed,

    /// <summary>Another folder than the confirmed one.</summary>
    Different,

    /// <summary>A copy: the confirmed folder still exists in its own place.</summary>
    Copy,

    /// <summary>The confirmed folder, but its identity or all its Placement data is gone.</summary>
    Reset,

    /// <summary>
    /// Phase 43D3A: it has the confirmed folder's identity but is in another place, and it can't be proven that the confirmed folder was
    /// moved there: the original can't be looked at now, or something else is in its place. It may be a copy, so it must be confirmed.
    /// </summary>
    Unverified,

    /// <summary>Can't be opened now. Never taken for empty, and nothing is created.</summary>
    Unavailable,

    /// <summary>The folder's identity file is damaged, not complete yet, or missing although the folder is in use. It is left as it is.</summary>
    Unreadable,

    /// <summary>The folder is from a newer version of the app.</summary>
    UpdateNeeded,
}

/// <param name="Space">The folder's identity (Personal Sync's existing manifest), or null when it has none yet.</param>
/// <param name="Folder">The folder as the user chose it. Local only.</param>
public sealed record PlacementSyncDestination(PlacementSyncDestinationStatus Status, Guid? Space, string Folder)
{
    public bool IsUsable => Status is not (PlacementSyncDestinationStatus.Unavailable or PlacementSyncDestinationStatus.Unreadable or PlacementSyncDestinationStatus.UpdateNeeded);
}

/// <summary>Phase 43D3: the destination the user confirmed. Part of the local state; never published.</summary>
/// <param name="Backup">The backup made just before.</param>
/// <param name="IsFinished">The first pass ran to the end. Until then the confirmed merge is continued, not compared again.</param>
public sealed record PlacementSyncJoined(Guid Space, string Folder, string Backup, bool IsFinished);

/// <summary>How much of something one side has.</summary>
public sealed record PlacementSyncAmounts(int Dates, int People, int Locations, int Rules, DateOnly? First, DateOnly? Last)
{
    public static PlacementSyncAmounts None { get; } = new(0, 0, 0, 0, null, null);
}

/// <summary>A value one side has and the other does not. May hold names: never log it.</summary>
public sealed record PlacementSyncAddition(string Key, string Value);

public sealed record PlacementSyncPersonLabel(string Name, AdmissionsRosterGroup? Role, bool? IsActive);

/// <summary>Phase 43D3: names for the ids in fields and conflicts, and which references are this computer. May hold names: never log it.</summary>
public sealed record PlacementSyncLabels(
    IReadOnlyDictionary<string, string> Places,
    IReadOnlyDictionary<string, PlacementSyncPersonLabel> People,
    string ThisComputer,
    IReadOnlyList<string> EarlierHere,
    IReadOnlyList<string> Others)
{
    public static PlacementSyncLabels From(PlacementSyncRecords records, string computer, IReadOnlyList<string> earlier)
    {
        ArgumentNullException.ThrowIfNull(records);
        var places = new Dictionary<string, string>(StringComparer.Ordinal);
        var people = new Dictionary<string, PlacementSyncPersonLabel>(StringComparer.Ordinal);
        var computers = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (key, field) in records.Fields)
        {
            foreach (var entry in field.Values.SelectMany(v => v.Seen.Entries))
            {
                computers.Add(entry.Key);
            }

            if (field.Values.Count == 0 || key.Split('/') is not [var kind, var id, "name"])
            {
                continue;
            }

            if (kind == "place")
            {
                places[id] = Text(field)!;
            }
            else if (kind == "person")
            {
                var role = records.Fields.GetValueOrDefault(PlacementSyncKeys.Person(id, "role"));
                var active = records.Fields.GetValueOrDefault(PlacementSyncKeys.Person(id, "active"));
                people[id] = new PlacementSyncPersonLabel(
                    Text(field)!,
                    Enum.TryParse<AdmissionsRosterGroup>(Text(role), out var group) ? group : null,
                    Text(active) is { } text ? text == PlacementSyncKeys.Active : null);
            }
        }

        foreach (var group in records.Places.Groups)
        {
            // One name for a combined location, also while its canonical original hasn't arrived.
            if (group.FirstOrDefault(places.ContainsKey) is { } named)
            {
                foreach (var id in group)
                {
                    places[id] = places[named];
                }
            }
        }

        computers.Remove(computer);
        computers.ExceptWith(earlier);
        return new PlacementSyncLabels(places, people, computer, earlier, [.. computers]);

        static string? Text(PlacementSyncField? field) => field is { Values.Count: > 0 } ? (field.Find(field.Shown?.Value ?? string.Empty) ?? field.Pick()).Value : null;
    }
}

/// <summary>Phase 43D3: exactly what the user is shown before confirming. Nothing was changed to make it.</summary>
/// <param name="SamePlaces">The same-named locations the user said are one, already taken into account here. Recorded only by confirming.</param>
public sealed record PlacementSyncPreview(
    PlacementSyncStatus Status,
    PlacementSyncDestination Destination,
    PlacementSyncComparison? Comparison = null,
    IReadOnlyList<PlacementSyncSamePlace>? SamePlaces = null)
{
    public IReadOnlyList<PlacementSyncSamePlace> SamePlaces { get; init; } = SamePlaces ?? [];
}

/// <summary>A decision made in the preview, with the choices that were on screen; it counts only if they are still the same choices.</summary>
public sealed record PlacementSyncPreparedDecision(PlacementSyncConflict Shown, PlacementSyncDecision Decision);

public enum PlacementSyncStep
{
    Checking,
    BackingUp,
    Combining,
    Deciding,
}

/// <param name="Status">Completed: combined and written to the folder on this computer. Interrupted: confirmed, and continued by the next pass. Anything else: nothing was changed.</param>
/// <param name="Decided">Prepared decisions that were recorded.</param>
/// <param name="NotDecided">Prepared decisions whose choices had changed; those conflicts are still open.</param>
public sealed record PlacementSyncConfirmResult(PlacementSyncStatus Status, PlacementSyncPassResult? Pass = null, string? Backup = null, int Decided = 0, int NotDecided = 0);

/// <param name="SamePlaces">Phase 43D3A: different locations with one name, each pair with what combining would do.</param>
public sealed record PlacementSyncReview(IReadOnlyList<PlacementSyncConflict> Conflicts, PlacementSyncLabels Labels, IReadOnlyList<PlacementSyncPlaceMerge> SamePlaces);

public enum PlacementBackupReason
{
    FirstSync,
    OtherFolder,
    BeforeRestore,

    /// <summary>Phase 43D3A: before two locations were combined here.</summary>
    Locations,

    /// <summary>The backup's description can't be read.</summary>
    Unknown,

    /// <summary>
    /// Phase 43D4A: not a backup but a copy of everything as it was found, damaged or not, when no backup could finish a restore. It is
    /// never usable, never counts as a backup, and all of them stay until the restore is finished; then the newest one does.
    /// </summary>
    Preserved,
}

/// <summary>Phase 43D4A (owner decision 3, 2026-12-20): what looking at the current Placement files found, when no backup can finish a restore.</summary>
public enum PlacementCurrentDataStatus
{
    /// <summary>Every file can be read, and the three are together exactly one state that was saved before. Only this can be kept.</summary>
    Ready,

    /// <summary>A file is damaged or from a newer version.</summary>
    NotValid,

    /// <summary>Every file can be read by itself, but nothing shows that they belong together.</summary>
    NotConsistent,

    /// <summary>No copy could be made, so nothing was looked at any further.</summary>
    NotPreserved,

    /// <summary>The files are one saved state, but this computer's synchronization record is from a newer version, and it isn't replaced without being understood.</summary>
    NeedsHelp,

    /// <summary>A backup is usable, or could only not be opened now. That is the way to finish.</summary>
    BackupAvailable,
    NothingToFinish,
    Busy,
}

public enum PlacementDataFile
{
    /// <summary>Assignments and locations.</summary>
    Placement,
    Rules,
    Roster,
}

/// <summary>Counts only, no names.</summary>
/// <param name="Token">With <see cref="PlacementCurrentDataStatus.Ready"/>: pass it back to keep exactly this. Also set whenever a copy was made.</param>
/// <param name="UnknownLocations">Locations that dates or rules name and the list of locations doesn't have. They are kept and reported, never removed.</param>
/// <param name="UnreadableEntries">Files of unsaved entries that can't be read. They stay where they are, and are in the copy.</param>
public sealed record PlacementCurrentData(PlacementCurrentDataStatus Status, string? Token = null, int Dates = 0, int People = 0, int Locations = 0, int UnknownLocations = 0, int UnreadableEntries = 0)
{
    public IReadOnlyList<(PlacementDataFile File, PlacementFileStatus Status)> Files { get; init; } = [];
}

/// <summary>One backup on this computer. Holds counts only, no names.</summary>
/// <param name="IsUsable">Complete, unchanged since it was made, and every file in it can be read. Anything else is damaged and can't be restored.</param>
/// <param name="IsNeeded">An unfinished synchronization or restore needs it, so it is kept whatever its age.</param>
public sealed record PlacementSyncBackup(string Id, long Number, DateTimeOffset Created, PlacementBackupReason Reason, int Dates, int People, int Locations, bool IsUsable, bool IsNeeded = false);

public enum PlacementSyncUnfinished
{
    None,

    /// <summary>A confirmed first synchronization did not run to the end.</summary>
    FirstSync,

    /// <summary>A restore did not run to the end.</summary>
    Restore,

    /// <summary>A restore did not run to the end and its note is damaged: a backup must be chosen again.</summary>
    RestoreUnknown,
}

/// <param name="Conflicts">Open conflicts, or null when they can't be read now.</param>
/// <param name="HasNoUsableBackup">Phase 43D4A: with an unfinished restore, there is no backup at all or every one is damaged.</param>
public sealed record PlacementSyncSituation(PlacementSyncStatus Status, PlacementSyncDestination Destination, bool IsJoined, PlacementSyncUnfinished Unfinished, int? Conflicts, bool HasNoUsableBackup = false);

/// <summary>
/// Phase 43D3 (approved Phase 43C design §8, §9): the steps around the engine that need the user: comparing, confirming with a backup
/// first, finishing what was interrupted, reviewing conflicts and restoring. The app uses it only
/// through <see cref="IPlacementSyncCoordinator"/> (Phase 43D4).
/// </summary>
public interface IPlacementSyncWorkflow
{
    /// <summary>What to show first. Changes nothing.</summary>
    Task<PlacementSyncSituation> LookAsync(string folder, CancellationToken cancellationToken = default);

    /// <summary>Compares this computer with the folder. Changes nothing anywhere.</summary>
    Task<PlacementSyncPreview> CompareAsync(string folder, IReadOnlyList<PlacementSyncSamePlace>? samePlaces = null, CancellationToken cancellationToken = default);

    /// <summary>The user confirmed exactly this preview: backup, then the first pass, then the decisions made in the preview.</summary>
    Task<PlacementSyncConfirmResult> ConfirmAsync(PlacementSyncPreview preview, IReadOnlyList<PlacementSyncPreparedDecision>? decisions = null, IProgress<PlacementSyncStep>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Continues a confirmed first synchronization that was interrupted.</summary>
    Task<PlacementSyncPassResult> FinishAsync(string folder, string? confirmedManyDates = null, CancellationToken cancellationToken = default);

    /// <summary>Open conflicts with what is needed to describe them, or null when they can't be read now.</summary>
    Task<PlacementSyncReview?> GetReviewAsync(CancellationToken cancellationToken = default);

    Task<bool> MarkShownAsync(IReadOnlyCollection<(string Id, string Token)> conflicts, CancellationToken cancellationToken = default);

    Task<PlacementSyncDecisionResult> DecideAsync(string folder, PlacementSyncConflict conflict, PlacementSyncDecision decision, CancellationToken cancellationToken = default);

    /// <summary>
    /// Phase 43D3A: the user confirmed exactly this: the two locations are one place. A backup first, then one pass records and publishes
    /// it. <see cref="PlacementSyncStatus.ComparisonChanged"/> when either location changed since; nothing is done then.
    /// </summary>
    Task<PlacementSyncConfirmResult> CombineAsync(string folder, PlacementSyncPlaceMerge merge, CancellationToken cancellationToken = default);

    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<PlacementSyncBackup>> ListBackupsAsync(CancellationToken cancellationToken = default);

    /// <summary>Phase 43D4A: there is no backup, or every one is damaged. False also while one can only not be opened.</summary>
    Task<bool> HasNoUsableBackupAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts the Placement, rules and roster files of a backup back on this computer, after backing up what is there now. Synchronization
    /// is off until a new comparison is confirmed; nothing in any folder changes; unsaved entries stay.
    /// </summary>
    Task<PlacementRestoreStatus> RestoreAsync(string backup, CancellationToken cancellationToken = default);

    /// <param name="startAgain">After <see cref="PlacementRestoreStatus.ChangedMeanwhile"/>: back up what is there now and restore from the beginning.</param>
    Task<PlacementRestoreStatus> FinishRestoreAsync(bool startAgain = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Phase 43D4A: only with an unfinished restore and no usable backup. Copies everything as it is, then checks the copy. It changes
    /// nothing else and decides nothing.
    /// </summary>
    Task<PlacementCurrentData> CheckCurrentDataAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The user confirmed exactly what <see cref="CheckCurrentDataAsync"/> found to be <see cref="PlacementCurrentDataStatus.Ready"/>. Everything is
    /// checked again; no Placement file is written. Synchronization stays off until a new comparison is confirmed.
    /// </summary>
    Task<PlacementRestoreStatus> KeepCurrentDataAsync(string token, CancellationToken cancellationToken = default);
}
