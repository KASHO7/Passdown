using System.Security.Cryptography;
using System.Text;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D2B (approved Phase 43C design §7): <see cref="IPlacementSyncEngine"/> over the real local Placement files and a folder. The
/// rules are in <see cref="PlacementSyncRecords"/>; this class reads and writes files in the order that makes every stop repairable:
/// own number and intended publications, records, local files, records again, publications, progress.
/// <para>Only this computer's own subfolder is ever written; nothing of another computer is changed or deleted. File times are never
/// looked at. Logs have counts and states only, never names or paths.</para>
/// <para>Locks: the pass lock first, then one local file at a time (the writer rule of <see cref="PlacementFileLock"/>). A save takes only
/// its file's lock, so the two can't block each other for good.</para>
/// Used only through <see cref="PlacementSyncWorkflow"/>.
/// </summary>
public sealed class PlacementSyncEngine : IPlacementSyncEngine
{
    /// <summary>More dates than this cleared or replaced by one pass needs the user's confirmation (approved design §9.3).</summary>
    public const int ManyDates = 20;

    private const int MaxFilesPerComputer = 1200;

    /// <summary>Pairs of same-named locations described at once. The rest follow when these are settled.</summary>
    private const int MaxMerges = 20;

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    private readonly FilePlacementStore _placement;
    private readonly FilePlacementRulesStore _rules;
    private readonly FileAdmissionsRosterStore _roster;
    private readonly FilePlacementRecoveryStore _recovery;
    private readonly string _stateDirectory;
    private readonly IPlacementSyncPendingEntries? _pending;
    private readonly TimeProvider _time;
    private readonly ILogger<PlacementSyncEngine>? _logger;
    private bool _saidLeftovers;

    /// <param name="stateDirectory">Local app data, never inside a synchronized folder.</param>
    public PlacementSyncEngine(
        FilePlacementStore placement,
        FilePlacementRulesStore rules,
        FileAdmissionsRosterStore roster,
        string recoveryDirectory,
        string stateDirectory,
        IPlacementSyncPendingEntries? pending = null,
        TimeProvider? time = null,
        ILogger<PlacementSyncEngine>? logger = null)
    {
        (_placement, _rules, _roster, _stateDirectory, _pending, _time, _logger) = (placement, rules, roster, stateDirectory, pending, time ?? TimeProvider.System, logger);
        _recovery = new FilePlacementRecoveryStore(recoveryDirectory);
    }

    /// <summary>For tests: called at each step that a stop could follow.</summary>
    internal Action<string>? At { get; set; }

    internal IAtomicWriteFaults? WriteFaults { get; set; }

    internal Action<string, string> Replace { get; set; } = SharedFileReplace.Replace;

    /// <summary>Phase 43D3A: makes a backup before a pass moves entries of a combined location into one row here. False stops the pass. Set by the workflow.</summary>
    internal Func<CancellationToken, Task<bool>>? BeforeCombining { get; set; }

    internal PlacementRestoreMarker RestoreMarker => field ??= new PlacementRestoreMarker(_stateDirectory);

    internal string StatePath => Path.Combine(_stateDirectory, "computer.json");

    public async Task<PlacementSyncComparisonResult> CompareAsync(string folder, CancellationToken cancellationToken = default)
    {
        using var turn = await PlacementFileLock.AcquireAsync(StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        if (turn is null)
        {
            return new PlacementSyncComparisonResult(PlacementSyncStatus.Busy);
        }

        if (RestoreMarker.Exists)
        {
            return new PlacementSyncComparisonResult(PlacementSyncStatus.RestoreUnfinished);
        }

        var (status, state) = await LoadStateAsync(cancellationToken).ConfigureAwait(false);
        return state is null ? new PlacementSyncComparisonResult(status) : (await CompareAsync(folder, state, [], cancellationToken).ConfigureAwait(false)).Result;
    }

    /// <summary>Phase 43D3: the comparison for the folder as it is now. Where a new confirmation is needed, it is made as a new start.</summary>
    internal async Task<PlacementSyncPreview> CompareAsync(string folder, IReadOnlyList<PlacementSyncSamePlace> samePlaces, CancellationToken cancellationToken)
    {
        using var turn = await PlacementFileLock.AcquireAsync(StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        if (turn is null)
        {
            return new PlacementSyncPreview(PlacementSyncStatus.Busy, new PlacementSyncDestination(PlacementSyncDestinationStatus.Unavailable, null, folder));
        }

        if (RestoreMarker.Exists)
        {
            return new PlacementSyncPreview(PlacementSyncStatus.RestoreUnfinished, new PlacementSyncDestination(PlacementSyncDestinationStatus.Unavailable, null, folder));
        }

        var (status, state) = await LoadStateAsync(cancellationToken).ConfigureAwait(false);
        var destination = await PlacementSyncDestinations.LookAsync(folder, state, cancellationToken).ConfigureAwait(false);
        if (state is null || !destination.IsUsable)
        {
            return new PlacementSyncPreview(state is null ? status : StatusOf(destination), destination);
        }

        if (destination.Status == PlacementSyncDestinationStatus.Confirmed)
        {
            return new PlacementSyncPreview(PlacementSyncStatus.Completed, destination); // nothing to confirm
        }

        var (result, _) = await CompareAsync(folder, state.IsJoined ? state.StartAgain() : state, samePlaces, cancellationToken).ConfigureAwait(false);
        return new PlacementSyncPreview(result.Status, destination, result.Comparison, samePlaces);
    }

    /// <summary>
    /// Phase 43D3: the user confirmed <paramref name="preview"/>. Compared again, backed up, then the first pass, which checks once more
    /// that the files it read are the compared ones before anything is saved, merged or published.
    /// </summary>
    /// <param name="backup">Makes the backup while no other pass can run; null when it could not be made.</param>
    /// <returns>The result, the backup, and whether the confirmation was recorded (the backup is then needed until the first pass is finished).</returns>
    internal async Task<(PlacementSyncPassResult Result, string? Backup, bool IsJoined)> ConfirmAsync(
        PlacementSyncPreview preview, Func<PlacementBackupReason, CancellationToken, Task<string?>> backup, Action<PlacementSyncStep>? step, CancellationToken cancellationToken)
    {
        using var turn = await PlacementFileLock.AcquireAsync(StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        if (turn is null)
        {
            return (new PlacementSyncPassResult(PlacementSyncStatus.Busy), null, false);
        }

        if (RestoreMarker.Exists)
        {
            return (new PlacementSyncPassResult(PlacementSyncStatus.RestoreUnfinished), null, false);
        }

        step?.Invoke(PlacementSyncStep.Checking);
        var (status, state) = await LoadStateAsync(cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            return (new PlacementSyncPassResult(status), null, false);
        }

        var folder = preview.Destination.Folder;
        var destination = await PlacementSyncDestinations.LookAsync(folder, state, cancellationToken).ConfigureAwait(false);
        if (!destination.IsUsable)
        {
            return (new PlacementSyncPassResult(StatusOf(destination)), null, false);
        }

        if (destination != preview.Destination || destination.Status == PlacementSyncDestinationStatus.Confirmed || preview.Comparison is not { } shown)
        {
            return (new PlacementSyncPassResult(PlacementSyncStatus.ComparisonChanged), null, false);
        }

        var reason = state.IsJoined ? PlacementBackupReason.OtherFolder : PlacementBackupReason.FirstSync;
        state = state.IsJoined ? state.StartAgain() : state;
        var (compared, ids) = await CompareAsync(folder, state, preview.SamePlaces, cancellationToken).ConfigureAwait(false);
        if (compared.Comparison is null || ids is null || compared.Comparison.Token != shown.Token)
        {
            return (new PlacementSyncPassResult(compared.Comparison is null ? compared.Status : PlacementSyncStatus.ComparisonChanged), null, false);
        }

        At?.Invoke("BeforeBackup");
        step?.Invoke(PlacementSyncStep.BackingUp);
        if (await backup(reason, cancellationToken).ConfigureAwait(false) is not { } made)
        {
            return (new PlacementSyncPassResult(PlacementSyncStatus.BackupFailed), null, false);
        }

        At?.Invoke("BackedUp");
        step?.Invoke(PlacementSyncStep.Combining);
        var space = destination.Space;
        if (space is null)
        {
            // The folder's first use: Personal Sync's own step, which never replaces an identity that is there, and its rule that only an
            // empty folder gets one. Looked at again, because files may have arrived since the comparison.
            if ((await PlacementSyncDestinations.LookAsync(folder, state, cancellationToken).ConfigureAwait(false)) is { IsUsable: false } now)
            {
                return (new PlacementSyncPassResult(StatusOf(now)), made, false);
            }

            var ensured = await SyncManifestService.WriteIdentityAsync(folder, Guid.NewGuid(), _time.GetUtcNow(), cancellationToken: cancellationToken).ConfigureAwait(false);
            if (ensured.Outcome != SyncManifestOutcome.Ready)
            {
                return (new PlacementSyncPassResult(PlacementSyncStatus.FolderUnavailable), made, false);
            }

            space = ensured.SyncSpaceId;
        }

        state = state with { IsJoined = true, Ids = ids.Table, Combining = Shared(preview.SamePlaces, ids), Destination = new PlacementSyncJoined(space!.Value, folder, made, false) };
        var (result, _) = await PassAsync(folder, state, null, null, cancellationToken, shown.Token).ConfigureAwait(false);
        return (result, made, (await LoadStateAsync(cancellationToken).ConfigureAwait(false)).State?.Destination?.Backup == made);
    }

    /// <summary>Phase 43D3: the state as it is, for describing the situation.</summary>
    internal async Task<(PlacementSyncStatus Status, PlacementSyncState? State, PlacementSyncDestination Destination)> LookAsync(string folder, CancellationToken cancellationToken)
    {
        using var turn = await PlacementFileLock.AcquireAsync(StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        if (turn is null)
        {
            return (PlacementSyncStatus.Busy, null, new PlacementSyncDestination(PlacementSyncDestinationStatus.Unavailable, null, folder));
        }

        var (status, state) = await LoadStateAsync(cancellationToken).ConfigureAwait(false);
        return (status, state, await PlacementSyncDestinations.LookAsync(folder, state, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Phase 43D3: the state while the caller already holds the pass lock.</summary>
    internal Task<(PlacementSyncStatus Status, PlacementSyncState? State)> LoadHeldStateAsync(CancellationToken cancellationToken) => LoadStateAsync(cancellationToken);

    internal Task SaveHeldStateAsync(PlacementSyncState state, CancellationToken cancellationToken) => SaveStateAsync(state, cancellationToken);

    /// <summary>Phase 43D3: the records of references this computer no longer uses. The backup made when each was given up has them.</summary>
    internal void RemoveEarlierRecords()
    {
        try
        {
            if (PlacementSyncStateFormat.Read(File.ReadAllText(StatePath)).State is { } state)
            {
                foreach (var directory in state.Earlier.Select(e => Path.Combine(_stateDirectory, e)).Where(Directory.Exists))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning("Placement sync: earlier records could not be removed ({ExceptionType}).", ex.GetType().Name);
        }
    }

    private static PlacementSyncStatus StatusOf(PlacementSyncDestination destination) => destination.Status switch
    {
        PlacementSyncDestinationStatus.Confirmed => PlacementSyncStatus.Completed,
        PlacementSyncDestinationStatus.Unavailable => PlacementSyncStatus.FolderUnavailable,
        PlacementSyncDestinationStatus.Unreadable => PlacementSyncStatus.FolderUnreadable,
        PlacementSyncDestinationStatus.UpdateNeeded => PlacementSyncStatus.UpdateNeeded,
        _ => PlacementSyncStatus.OtherFolder,
    };

    public async Task<PlacementSyncPassResult> JoinAsync(
        string folder, string comparisonToken, IReadOnlyCollection<PlacementSyncSamePlace>? samePlaces = null, CancellationToken cancellationToken = default)
    {
        using var turn = await PlacementFileLock.AcquireAsync(StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        if (turn is null)
        {
            return new PlacementSyncPassResult(PlacementSyncStatus.Busy);
        }

        if (RestoreMarker.Exists)
        {
            return new PlacementSyncPassResult(PlacementSyncStatus.RestoreUnfinished);
        }

        var (status, state) = await LoadStateAsync(cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            return new PlacementSyncPassResult(status);
        }

        if (!state.IsJoined)
        {
            var (compared, ids) = await CompareAsync(folder, state, samePlaces ?? [], cancellationToken).ConfigureAwait(false);
            if (compared.Comparison is null)
            {
                return new PlacementSyncPassResult(compared.Status);
            }

            if (compared.Comparison.Token != comparisonToken || ids is null)
            {
                return new PlacementSyncPassResult(PlacementSyncStatus.ComparisonChanged);
            }

            state = state with { IsJoined = true, Ids = ids.Table, Combining = Shared(samePlaces ?? [], ids) };
            if (!await TrySaveAsync(() => SaveStateAsync(state, cancellationToken)).ConfigureAwait(false))
            {
                return new PlacementSyncPassResult(PlacementSyncStatus.Interrupted);
            }

            At?.Invoke("Joined");
        }

        return (await PassAsync(folder, state, null, null, cancellationToken).ConfigureAwait(false)).Result;
    }

    public async Task<PlacementSyncPassResult> SyncAsync(string folder, string? confirmedManyDates = null, CancellationToken cancellationToken = default) =>
        (await LockedPassAsync(folder, confirmedManyDates, null, cancellationToken).ConfigureAwait(false)).Result;

    public async Task<IReadOnlyList<PlacementSyncConflict>?> GetConflictsAsync(CancellationToken cancellationToken = default) =>
        (await GetReviewAsync(cancellationToken).ConfigureAwait(false))?.Conflicts;

    internal async Task<PlacementSyncReview?> GetReviewAsync(CancellationToken cancellationToken)
    {
        using var turn = await PlacementFileLock.AcquireAsync(StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        return turn is not null && !RestoreMarker.Exists
            && (await LoadStateAsync(cancellationToken).ConfigureAwait(false)).State is { IsJoined: true } state
            && (await LoadRecordsAsync(state, cancellationToken).ConfigureAwait(false)).Records is { } records
                ? new PlacementSyncReview(records.Conflicts(), PlacementSyncLabels.From(records, state.Computer, state.Earlier), MergesOf(records, new PlacementSyncIds(state.Ids)))
                : null;
    }

    /// <summary>Phase 43D3A: combines two locations as shown in <paramref name="merge"/>, after a backup. Refused when either changed since.</summary>
    internal async Task<(PlacementSyncPassResult Result, bool IsCombined)> CombineAsync(string folder, PlacementSyncPlaceMerge merge, CancellationToken cancellationToken)
    {
        var (result, _) = await LockedPassAsync(folder, null, null, cancellationToken, merge).ConfigureAwait(false);
        return (result, result.Status is PlacementSyncStatus.Completed or PlacementSyncStatus.Interrupted);
    }

    /// <summary>
    /// Pairs name this computer's own locations as its files do: until the first confirmation is saved it has no lasting reference, so the
    /// shared id of an old-style location is another one at every look.
    /// </summary>
    private static PlacementSyncPlaceMerge[] MergesOf(PlacementSyncRecords records, PlacementSyncIds ids) =>
        [.. records.SameNamedPlaces().Take(MaxMerges).Select(p => records.PreviewCombining(p.One, p.Other)).OfType<PlacementSyncPlaceMerge>()
            .Select(m => m with { One = m.One with { Id = ids.ToLocal(m.One.Id) }, Other = m.Other with { Id = ids.ToLocal(m.Other.Id) } })];

    private static PlacementSyncSamePlace[]? Shared(IReadOnlyCollection<PlacementSyncSamePlace> pairs, PlacementSyncIds ids) =>
        pairs.Count == 0 ? null : [.. pairs.Select(p => p with { One = ids.ToShared(p.One), Other = ids.ToShared(p.Other) })];

    public async Task<bool> MarkShownAsync(IReadOnlyCollection<(string Id, string Token)> conflicts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        using var turn = await PlacementFileLock.AcquireAsync(StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        if (turn is null || RestoreMarker.Exists
            || (await LoadStateAsync(cancellationToken).ConfigureAwait(false)).State is not { IsJoined: true } state
            || (await LoadRecordsAsync(state, cancellationToken).ConfigureAwait(false)).Records is not { } records)
        {
            return false;
        }

        var all = conflicts.Select(c => records.MarkShown(c.Id, c.Token)).ToArray().All(shown => shown);
        return await TrySaveAsync(() => SavePartsAsync(state, records, cancellationToken)).ConfigureAwait(false) && all;
    }

    public async Task<PlacementSyncDecisionResult> DecideAsync(
        string folder, string conflictId, string token, PlacementSyncDecision decision, CancellationToken cancellationToken = default)
    {
        var (result, decided) = await LockedPassAsync(
            folder, null, (records, computer, number, mayChoose) => !mayChoose(conflictId, decision) ? PlacementSyncDecisionStatus.NotEligible : records.Decide(conflictId, token, decision, computer, number), cancellationToken).ConfigureAwait(false);
        return new PlacementSyncDecisionResult(decided ?? PlacementSyncDecisionStatus.NotPossibleNow, result);
    }

    /// <summary>Phase 43D3: decisions the user made one by one in the first comparison, recorded and published in one pass. Returns how many were recorded.</summary>
    internal async Task<(PlacementSyncPassResult Result, int Decided)> DecideAllAsync(
        string folder, IReadOnlyList<(string Id, string Token, PlacementSyncDecision Decision)> decisions, CancellationToken cancellationToken)
    {
        var count = 0;
        var (result, decided) = await LockedPassAsync(
            folder,
            null,
            (records, computer, number, mayChoose) =>
            {
                count = decisions.Count(d => mayChoose(d.Id, d.Decision) && records.Decide(d.Id, d.Token, d.Decision, computer, number) == PlacementSyncDecisionStatus.Decided);
                return count > 0 ? PlacementSyncDecisionStatus.Decided : PlacementSyncDecisionStatus.Stale;
            },
            cancellationToken).ConfigureAwait(false);
        return (result, decided == PlacementSyncDecisionStatus.Decided ? count : 0);
    }

    /// <summary>Records what the user chose with this computer's number. The last argument says whether the roster allows a choice (Phase 43D4A).</summary>
    private delegate PlacementSyncDecisionStatus Decide(PlacementSyncRecords records, string computer, long number, Func<string, PlacementSyncDecision, bool> mayChoose);

    private async Task<(PlacementSyncPassResult Result, PlacementSyncDecisionStatus? Decided)> LockedPassAsync(
        string folder, string? confirmed, Decide? decide, CancellationToken cancellationToken, PlacementSyncPlaceMerge? merge = null)
    {
        using var turn = await PlacementFileLock.AcquireAsync(StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        if (turn is null)
        {
            return (new PlacementSyncPassResult(PlacementSyncStatus.Busy), null);
        }

        // Phase 43D3A: the local files may be half from a backup. They are neither read as a choice nor shared.
        if (RestoreMarker.Exists)
        {
            return (new PlacementSyncPassResult(PlacementSyncStatus.RestoreUnfinished), null);
        }

        var (status, state) = await LoadStateAsync(cancellationToken).ConfigureAwait(false);
        return state is null ? (new PlacementSyncPassResult(status), null)
            : !state.IsJoined ? (new PlacementSyncPassResult(PlacementSyncStatus.NotJoined), null)
            : await PassAsync(folder, state, confirmed, decide, cancellationToken, merge: merge).ConfigureAwait(false);
    }

    private async Task<(PlacementSyncPassResult Result, PlacementSyncDecisionStatus? Decided)> PassAsync(
        string folder,
        PlacementSyncState state,
        string? confirmed,
        Decide? decide,
        CancellationToken cancellationToken,
        string? confirmedToken = null,
        PlacementSyncPlaceMerge? merge = null)
    {
        var saved = state; // as it is in its file

        // 0. Phase 43D3: the folder the user confirmed, and no other.
        if (state.Destination is { } joined && confirmedToken is null)
        {
            var destination = await PlacementSyncDestinations.LookAsync(folder, state, cancellationToken).ConfigureAwait(false);
            if (destination.Status != PlacementSyncDestinationStatus.Confirmed)
            {
                return (new PlacementSyncPassResult(StatusOf(destination)), null);
            }

            state = state with { Destination = joined with { Space = destination.Space!.Value, Folder = folder } }; // moved, or its identity file replaced
        }

        // 1. The local files, strictly.
        var (localStatus, local, files) = await ReadLocalAsync(state, cancellationToken).ConfigureAwait(false);
        if (local is null)
        {
            return (new PlacementSyncPassResult(localStatus), null);
        }

        var ids = new PlacementSyncIds(state.Ids).Including(local, state.Computer);
        var values = PlacementSyncProjection.Project(local, ids, out var unusable);

        var (recordsStatus, loaded, lost) = await LoadRecordsAsync(state, cancellationToken).ConfigureAwait(false);
        if (loaded is null)
        {
            return (new PlacementSyncPassResult(recordsStatus), null);
        }

        // The folder, and whether this computer's own files there are its own. With lost records, everything is read again.
        if (await ReadFolderAsync(folder, lost.Count == 0 ? state : state with { Read = new Dictionary<string, string>() }, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return (new PlacementSyncPassResult(PlacementSyncStatus.FolderUnavailable), null);
        }

        if (found.Own.Values.Any(f => f.Status == PlacementSyncFileStatus.UnsupportedVersion))
        {
            return (new PlacementSyncPassResult(PlacementSyncStatus.UpdateNeeded, Skipped: found.Skipped), null);
        }

        if (IsReferenceShared(state, loaded, found, lost))
        {
            _logger?.LogWarning("Placement sync: this computer's reference is also used by a copy or an older state of it; it takes a new one.");
            return (new PlacementSyncPassResult(
                await TrySaveAsync(() => SaveStateAsync(PlacementSyncState.New(ids.Table), cancellationToken)).ConfigureAwait(false) ? PlacementSyncStatus.NewReference : PlacementSyncStatus.Interrupted), null);
        }

        if (confirmedToken is not null)
        {
            if (TokenOf(local, found) != confirmedToken)
            {
                return (new PlacementSyncPassResult(PlacementSyncStatus.ComparisonChanged), null);
            }

            if (!await TrySaveAsync(() => SaveStateAsync(state, cancellationToken)).ConfigureAwait(false))
            {
                return (new PlacementSyncPassResult(PlacementSyncStatus.BackupFailed), null);
            }

            saved = state;
            At?.Invoke("Joined");
        }

        // 2. Local edits, knowing only what was shown here before.
        var records = loaded.Copy();
        foreach (var part in lost)
        {
            if (found.Own.GetValueOrDefault(part) is { Status: PlacementSyncFileStatus.Valid } own
                && (own.File ?? PlacementSyncFileFormat.Read(own.Text!, state.Computer).File) is { } file)
            {
                records.Merge(file.Fields);
            }
        }

        var number = state.Edits + 1;
        var capture = records.Capture(values, unusable, state.Computer, number);
        PlacementSyncDecisionStatus? decided = null;

        // Phase 43D4A: a choice is an assignment too, so Admissions One's rule applies to it, with every roster conflict known here.
        var chosen = new List<(PlacementSyncConflict Conflict, PlacementSyncDecision Decision)>();
        bool IsAllowed(AdmissionsRoster saved, PlacementSyncConflict conflict, PlacementSyncDecision decision) =>
            PlacementSyncEligibility.MayChoose(conflict, decision, saved.WithUnsettled(PlacementSyncEligibility.Unsettled(records.Fields, saved)), DateOnly.FromDateTime(EasternTimeZone.ConvertFromUtc(_time.GetUtcNow()).DateTime));
        if (decide is not null)
        {
            decided = decide(records, state.Computer, number, (id, decision) =>
            {
                if (records.Conflicts().FirstOrDefault(c => c.Id == id) is not { } conflict || !PlacementEligibility.IsRestricted(PlacementSyncKeys.PlaceOf(conflict.Candidates[0].Key)))
                {
                    return true;
                }

                chosen.Add((conflict, decision));
                return IsAllowed(local.Roster, conflict, decision) || !chosen.Remove((conflict, decision));
            });
            if (decided != PlacementSyncDecisionStatus.Decided)
            {
                return (PlacementSyncPassResult.WithConflicts(PlacementSyncStatus.Completed, records.Conflicts()) with { Skipped = found.Skipped }, decided);
            }
        }

        // 3. The other computers' values.
        foreach (var file in found.Others)
        {
            records.Merge(file.Fields);
        }

        // Phase 43D3A: locations the user confirmed are one, shown with exactly what is here now.
        if (merge is not null)
        {
            if (records.PreviewCombining(ids.ToShared(merge.One.Id), ids.ToShared(merge.Other.Id))?.Token != merge.Token)
            {
                return (new PlacementSyncPassResult(PlacementSyncStatus.ComparisonChanged), null);
            }

            state = state with { Combining = [.. state.Combining ?? [], .. Shared([merge.Pair], ids)!] };
        }

        var combined = (state.Combining ?? []).Count(p => records.Combine(p.One, p.Other, state.Computer, number));

        var plan = records.Plan(values, await HeldAsync(ids, cancellationToken).ConfigureAwait(false), unusable);
        if (capture.ReplacedDates > ManyDates || plan.ReplacedDates > ManyDates)
        {
            var token = HashOf(capture.Edits.Select(k => $"{k}\t{values.GetValueOrDefault(k)}").Concat(plan.Changes.Select(c => $"{c.Key}\t{c.Expected}\t{c.Value}")).Order(StringComparer.Ordinal));
            if (token != confirmed)
            {
                return (new PlacementSyncPassResult(PlacementSyncStatus.ManyDates, Skipped: found.Skipped, ManyDatesToken: token), null);
            }
        }

        if ((merge is not null || plan.Combine.Count > 0) && confirmedToken is null && BeforeCombining is { } backup && !await backup(cancellationToken).ConfigureAwait(false))
        {
            return (new PlacementSyncPassResult(PlacementSyncStatus.BackupFailed), null);
        }

        // 4. Own number and intended publications, then the records: from here on a stop anywhere is finished by the next pass.
        state = state with { Ids = ids.Table, Edits = capture.Edits.Count > 0 || decided is not null || combined > 0 ? number : state.Edits };
        var publish = new Dictionary<string, string>(StringComparer.Ordinal);
        var postponed = false;
        var blocked = new List<PlacementSyncBlockedFile>();
        foreach (var fields in records.Fields.Where(f => f.Value.Values.Count > 0).GroupBy(f => PlacementSyncKeys.PartOf(f.Key), StringComparer.Ordinal))
        {
            var part = fields.Key;
            var there = found.Own.GetValueOrDefault(part);
            var last = state.Published.GetValueOrDefault(part)?[^1].Hash;
            if (last is not null && last == there?.Publication && !records.ChangedParts.Contains(part))
            {
                continue;
            }

            var file = PlacementSyncFileFormat.Create(state.Computer, part, fields.ToDictionary(f => f.Key, f => f.Value.Values, StringComparer.Ordinal));
            var text = PlacementSyncFileFormat.Write(file);
            var publication = PlacementSyncFileFormat.PublicationOf(text)!;
            if (last != publication)
            {
                state = state.WithPublication(part, new PlacementSyncPublication(publication, file.Edits));
            }

            if (there?.Status == PlacementSyncFileStatus.Inaccessible)
            {
                postponed = true; // in use: what it should become is recorded, so a later pass writes it
                blocked.Add(new PlacementSyncBlockedFile(part, null, false, null));
            }
            else if (there?.Publication != publication)
            {
                publish[part] = text;
            }
        }

        var received = new List<string>();
        var published = 0;
        bool IsWrittenAgain(PlacementSyncSkippedFile file) => file.Computer == state.Computer
            && Path.GetFileNameWithoutExtension(file.File) is var part && publish.ContainsKey(part) && blocked.All(b => b.Part != part);
        PlacementSyncPassResult Result(PlacementSyncStatus status) => PlacementSyncPassResult.WithConflicts(status, records.Conflicts()) with
        {
            LocalEdits = capture.Edits.Count, Received = received.Count, Published = published, Waiting = plan.Waiting, Held = plan.Held,
            ChangedFields = received, Skipped = [.. found.Skipped.Where(s => !IsWrittenAgain(s))], Blocked = blocked,
        };
        try
        {
            state = state with { Parts = [.. state.Parts.Concat(records.ChangedParts).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)] };
            if (records.ChangedParts.Count > 0 || publish.Count > 0)
            {
                // Phase 43D4A: the roster as it is saved now, with what this pass just received; it stays so until the choice is recorded.
                IDisposable? turn = null;
                if (chosen.Count > 0)
                {
                    (turn, var now) = await _roster.HoldAsync(cancellationToken).ConfigureAwait(false);
                    if (!chosen.All(c => IsAllowed(now, c.Conflict, c.Decision)))
                    {
                        turn.Dispose();
                        return (PlacementSyncPassResult.WithConflicts(PlacementSyncStatus.Completed, loaded.Conflicts()) with { Skipped = found.Skipped }, PlacementSyncDecisionStatus.NotEligible);
                    }
                }

                using var held = turn;
                await SaveStateAsync(state, cancellationToken).ConfigureAwait(false);
                saved = state;
                At?.Invoke("NumberSaved");
                await SavePartsAsync(state, records, cancellationToken, isRosterHeld: held is not null).ConfigureAwait(false);
                At?.Invoke("RecordsSaved");
            }

            // 5. The local files: places and order, rules, roster, then dates.
            await WriteLocalAsync(plan, ids, records, received, cancellationToken).ConfigureAwait(false);
            await SavePartsAsync(state, records, cancellationToken).ConfigureAwait(false);
            At?.Invoke("WrittenRecorded");

            // 6. This computer's files.
            var own = Path.Combine(SyncPathService.GetAdmissionsPlacementDirectoryPath(folder), state.Computer);
            RemoveUnfinished(own, IsPartFile);
            RemoveUnfinished(_stateDirectory, name => name is "computer.json" or "restore.json");
            RemoveUnfinished(Path.Combine(_stateDirectory, state.Computer), IsPartFile);

            foreach (var (part, text) in publish.OrderBy(p => p.Key == PlacementSyncKeys.SetupPart ? 0 : 1).ThenBy(p => p.Key, StringComparer.Ordinal))
            {
                try
                {
                    await WriteAsync(Path.Combine(own, part + ".json"), text, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Phase 43D2B1: in use by another program, usually. The old file is whole and the newer one stays recorded as intended,
                    // so every later pass tries again; one blocked file must not keep the others from being published.
                    var second = (ex as SharedFileReplaceException)?.SecondError;
                    var error = ex is SharedFileReplaceException refused ? refused.FirstError : SharedFileReplace.ErrorOf(ex);
                    _logger?.LogWarning(
                        "Placement sync: a file could not be published ({ExceptionType}, system error {Error}; second way {Second}). The earlier file is whole, the new one waits, and {Published} others were published; a later pass tries again.",
                        ex.GetType().Name, error, second is null ? "not tried" : $"tried, system error {second}", published);
                    blocked.Add(new PlacementSyncBlockedFile(part, error, second is not null, second));
                    postponed = true;
                    continue;
                }

                published++;
                At?.Invoke("Published");
            }

            // 7. Progress. Without it the next pass only reads again.
            var done = state with { Combining = null, Destination = postponed || state.Destination is null ? state.Destination : state.Destination with { IsFinished = true }, Read = found.Read, Files = [.. files.Concat(LocalFiles().Where(File.Exists).Select(f => Path.GetFileName(f))).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)] };
            if (PlacementSyncStateFormat.Write(done) != PlacementSyncStateFormat.Write(saved)) // a moved folder's new place too, or a copy made later would be compared with the first place
            {
                await SaveStateAsync(done, cancellationToken).ConfigureAwait(false);
            }

            At?.Invoke("Done");
            return (Result(postponed ? PlacementSyncStatus.Interrupted : PlacementSyncStatus.Completed), decided);
        }
        catch (InvalidDataException)
        {
            return (Result(PlacementSyncStatus.LocalFileUnreadable), decided);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            _logger?.LogWarning("Placement sync: a file could not be written ({ExceptionType}, system error {Error}); the next pass continues.", ex.GetType().Name, SharedFileReplace.ErrorOf(ex));
            return (Result(PlacementSyncStatus.Interrupted), decided);
        }
    }

    private async Task WriteLocalAsync(PlacementSyncPlan plan, PlacementSyncIds ids, PlacementSyncRecords records, List<string> received, CancellationToken cancellationToken)
    {
        var locations = plan.Changes.Where(c => c.Key == PlacementSyncKeys.Order || (c.Key.StartsWith("place/", StringComparison.Ordinal) && !c.Key.EndsWith("/color", StringComparison.Ordinal))).ToArray();
        var days = plan.Changes.Where(c => c.Key.StartsWith("day/", StringComparison.Ordinal)).GroupBy(c => c.Key[4..14]).ToDictionary(g => DateOnly.ParseExact(g.Key, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), g => g.ToArray());
        var people = plan.Changes.Where(c => c.Key.StartsWith("person/", StringComparison.Ordinal)).ToArray();
        var rules = plan.Changes.Except(locations).Except(people).Where(c => !c.Key.StartsWith("day/", StringComparison.Ordinal)).ToArray();
        var applied = new List<PlacementSyncChange>();

        // Combined locations first, each in one write per file: the dates with the row, then the rules. If anything was saved there
        // meanwhile, the rows stay as they are until the next pass.
        foreach (var combine in plan.Combine)
        {
            if (!await _placement.RearrangeAsync((saved, dates) => PlacementSyncProjection.CombineRows(saved, dates, combine, ids), cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            records.MarkCombined(combine, k => !PlacementSyncKeys.IsInRulesFile(k));
            received.AddRange(combine.Values.Keys.Where(k => !PlacementSyncKeys.IsInRulesFile(k)));
            At?.Invoke("PlacesCombined");
            var isDone = false;
            await _rules.UpdateAsync(
                saved =>
                {
                    var changed = PlacementSyncProjection.CombineRows(saved, combine, ids, _time.GetUtcNow());
                    isDone = changed is not null;
                    return changed ?? saved;
                },
                cancellationToken).ConfigureAwait(false);
            if (isDone)
            {
                records.MarkCombined(combine, PlacementSyncKeys.IsInRulesFile);
                received.AddRange(combine.Values.Keys.Where(PlacementSyncKeys.IsInRulesFile));
            }

            At?.Invoke("RulesCombined");
        }

        if (locations.Length > 0)
        {
            string? order = null;
            await _placement.UpdateAllAsync(
                saved =>
                {
                    (var changed, var done) = PlacementSyncProjection.ApplyLocations(saved, locations, ids);
                    (order, applied) = (string.Join(' ', changed.Select(l => ids.ToShared(l.Id))), [.. done]);
                    return changed;
                },
                [],
                (_, day, _) => day,
                cancellationToken).ConfigureAwait(false);
            Written(order);
            At?.Invoke("LocationsWritten");
        }

        if (rules.Length > 0)
        {
            await _rules.UpdateAsync(
                saved =>
                {
                    (var changed, var done) = PlacementSyncProjection.ApplyRules(saved, rules, ids, _time.GetUtcNow());
                    applied = [.. done];
                    return changed;
                },
                cancellationToken).ConfigureAwait(false);
            Written(null);
            At?.Invoke("RulesWritten");
        }

        if (people.Length > 0)
        {
            await _roster.UpdateAsync(
                saved =>
                {
                    (var changed, var done) = PlacementSyncProjection.ApplyRoster(saved, people);
                    applied = [.. done];
                    return changed;
                },
                cancellationToken).ConfigureAwait(false);
            Written(null);
            At?.Invoke("RosterWritten");
        }

        if (days.Count > 0)
        {
            HashSet<string>? places = null;
            await _placement.UpdateAllAsync(
                null,
                days.Keys,
                (date, saved, known) =>
                {
                    places ??= known.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
                    var (changed, done) = PlacementSyncProjection.ApplyDay(date, saved, days[date], ids, places);
                    applied.AddRange(done);
                    return changed;
                },
                cancellationToken).ConfigureAwait(false);
            Written(null);
            At?.Invoke("DatesWritten");
        }

        void Written(string? order)
        {
            records.MarkWritten(applied, order);
            received.AddRange(applied.Select(c => c.Key));
            applied = [];
        }
    }

    private async Task<(PlacementSyncComparisonResult Result, PlacementSyncIds? Ids)> CompareAsync(
        string folder, PlacementSyncState state, IReadOnlyCollection<PlacementSyncSamePlace> samePlaces, CancellationToken cancellationToken)
    {
        // As a computer that has not read or published anything yet; only a lost file counts as missing when it was there before.
        var fresh = state with { Read = new Dictionary<string, string>(), Files = [] };
        var (localStatus, local, _) = await ReadLocalAsync(fresh, cancellationToken).ConfigureAwait(false);
        if (local is null)
        {
            return (new PlacementSyncComparisonResult(localStatus), null);
        }

        if (await ReadFolderAsync(folder, fresh, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return (new PlacementSyncComparisonResult(PlacementSyncStatus.FolderUnavailable), null);
        }

        var before = new PlacementSyncIds(state.Ids).Including(local, state.Computer);
        var token = TokenOf(local, found);

        var theirs = new PlacementSyncRecords();
        foreach (var file in found.Others.Concat(found.Own.Values.Select(o => o.File).OfType<PlacementSyncFile>()))
        {
            theirs.Merge(file.Fields);
        }

        var ids = before;
        var values = PlacementSyncProjection.Project(local, ids, out var unusable);
        var mine = new PlacementSyncRecords();
        mine.Capture(values, unusable, state.Computer, state.Edits + 1);
        var both = mine.Copy();
        both.Merge(theirs.Fields.Select(f => KeyValuePair.Create(f.Key, f.Value.Values)));

        // Phase 43D3A: a common name only lists a pair. Together only where the user said so, or a decision in the folder does.
        foreach (var pair in Shared(samePlaces, before) ?? [])
        {
            if (!both.SameNamedPlaces().Any(p => (p.One == both.Places.Canonical(pair.One) && p.Other == both.Places.Canonical(pair.Other)) || (p.Other == both.Places.Canonical(pair.One) && p.One == both.Places.Canonical(pair.Other)))
                || !both.Combine(pair.One, pair.Other, state.Computer, state.Edits + 1))
            {
                return (new PlacementSyncComparisonResult(PlacementSyncStatus.ComparisonChanged), null);
            }
        }

        var chosenHere = Chosen(mine);
        var chosenThere = Chosen(theirs);
        var datesHere = chosenHere.Where(k => k.StartsWith("day/", StringComparison.Ordinal)).Select(k => k[4..14]).ToHashSet(StringComparer.Ordinal);
        var datesThere = chosenThere.Where(k => k.StartsWith("day/", StringComparison.Ordinal)).Select(k => k[4..14]).ToHashSet(StringComparer.Ordinal);
        var open = both.Conflicts();
        var undecided = open.SelectMany(c => c.Candidates).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        var held = await HeldAsync(ids, cancellationToken).ConfigureAwait(false);
        var plan = both.Copy().Plan(values, held, unusable);
        return (new PlacementSyncComparisonResult(PlacementSyncStatus.Completed, new PlacementSyncComparison(
            token,
            chosenHere.Count(k => chosenThere.Contains(k) && !undecided.Contains(k)),
            chosenHere.Count(k => !chosenThere.Contains(k)),
            chosenThere.Count(k => !chosenHere.Contains(k)),
            datesHere.Count(d => !datesThere.Contains(d)),
            datesThere.Count(d => !datesHere.Contains(d)),
            chosenThere.Count(k => k.StartsWith("day/", StringComparison.Ordinal) && datesHere.Contains(k[4..14]) && !chosenHere.Contains(k) && !undecided.Contains(k) && !k.EndsWith("/closed", StringComparison.Ordinal)),
            open,
            MergesOf(both, ids),
            found.Skipped)
        {
            Here = Amounts(mine, chosenHere),
            There = Amounts(theirs, chosenThere),
            AddedHere = Added(theirs, chosenThere, chosenHere),
            AddedThere = Added(mine, chosenHere, chosenThere),
            Waiting = plan.Waiting,
            Unsaved = held.Count,
            NotShared = unusable.Count,
            Labels = PlacementSyncLabels.From(both, state.Computer, state.Earlier),
        }), ids);

        PlacementSyncAddition[] Added(PlacementSyncRecords from, HashSet<string> chosen, HashSet<string> alreadyThere) =>
            [.. chosen.Where(k => !alreadyThere.Contains(k) && !undecided.Contains(k)).Order(StringComparer.Ordinal)
                .Select(k => new PlacementSyncAddition(k, PlacementSyncField.PickOf(both.Places.Members(PlacementSyncKeys.PlaceOf(k) ?? string.Empty).Select(p => p.Length == 0 ? k : PlacementSyncKeys.WithPlace(k, p)).SelectMany(o => from.Fields.GetValueOrDefault(o)?.Values ?? [])).Value))];

        PlacementSyncAmounts Amounts(PlacementSyncRecords records, HashSet<string> chosen)
        {
            var dates = chosen.Where(k => k.StartsWith("day/", StringComparison.Ordinal)).Select(k => k[4..14]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(d => DateOnly.ParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            return new PlacementSyncAmounts(
                dates.Length,
                chosen.Count(k => k.StartsWith("person/", StringComparison.Ordinal) && k.EndsWith("/name", StringComparison.Ordinal)),
                records.Fields.Where(f => f.Key.StartsWith("place/", StringComparison.Ordinal) && f.Key.EndsWith("/name", StringComparison.Ordinal) && f.Value.Values.Count > 0).Select(f => both.Places.CanonicalKey(f.Key)).Distinct(StringComparer.Ordinal).Count(),
                chosen.Count(k => k.StartsWith("rule/", StringComparison.Ordinal) || k.StartsWith("choice/", StringComparison.Ordinal) || k.StartsWith("range/", StringComparison.Ordinal)),
                dates.Length > 0 ? dates[0] : null,
                dates.Length > 0 ? dates[^1] : null);
        }

        // Not the values a new installation has anyway, and not blanks. A combined location's entry counts once.
        HashSet<string> Chosen(PlacementSyncRecords records) =>
            records.Fields.Where(f => f.Value.Values.Any(v => v.Value.Length > 0 && !v.Seen.IsNone)).Select(f => both.Places.CanonicalKey(f.Key)).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Exactly what was compared: every local value and every file of the folder that was read.</summary>
    private static string TokenOf(PlacementSyncLocal local, FolderContents found) =>
        HashOf(PlacementSyncProjection.Project(local, new PlacementSyncIds([]), out _).Select(p => $"{p.Key}\t{p.Value}").Order(StringComparer.Ordinal)
            .Concat(found.Read.Select(r => $"{r.Key}\t{r.Value}").Order(StringComparer.Ordinal)));

    private IEnumerable<string> LocalFiles() => [_placement.FilePath, _rules.FilePath, _roster.FilePath];

    private async Task<(PlacementSyncStatus Status, PlacementSyncLocal? Local, IReadOnlyList<string> Files)> ReadLocalAsync(PlacementSyncState state, CancellationToken cancellationToken)
    {
        var (placementStatus, locations, days) = await _placement.LoadAllAsync(cancellationToken).ConfigureAwait(false);
        var rules = await _rules.LoadAsync(cancellationToken).ConfigureAwait(false);
        var roster = await _roster.LoadSavedAsync(cancellationToken).ConfigureAwait(false);
        var files = LocalFiles().Select(f => Path.GetFileName(f)).Zip([placementStatus, rules.Status, roster.Status]).ToArray();
        if (files.Any(f => f.Second is not (PlacementFileStatus.Valid or PlacementFileStatus.Missing)))
        {
            return (PlacementSyncStatus.LocalFileUnreadable, null, []);
        }

        if (files.Any(f => f.Second == PlacementFileStatus.Missing && state.Files.Contains(f.First)))
        {
            return (PlacementSyncStatus.LocalFileMissing, null, []);
        }

        return (PlacementSyncStatus.Completed, new PlacementSyncLocal(locations, days, rules.Rules, roster.Roster), [.. files.Where(f => f.Second == PlacementFileStatus.Valid).Select(f => f.First)]);
    }

    /// <summary>Fields with something typed but not saved, on screen or kept from an earlier run. Their values stay local and private.</summary>
    private async Task<IReadOnlySet<string>> HeldAsync(PlacementSyncIds ids, CancellationToken cancellationToken)
    {
        var kept = await _recovery.PeekAsync(cancellationToken).ConfigureAwait(false);
        return kept.SelectMany(e => e.Fields.Select(f => (e.Date, f.Field))).Concat(_pending?.Current ?? [])
            .Select(p => PlacementSyncKeys.Day(p.Item1, p.Item2, ids.ToShared(p.Item2.LocationId)))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// True when something wrote with this computer's reference that this state doesn't know: a copied profile, or a state put back from a
    /// backup. Two writers with one reference would reuse edit numbers, and one's edit could silently win.
    /// </summary>
    private static bool IsReferenceShared(PlacementSyncState state, PlacementSyncRecords records, FolderContents found, IReadOnlyCollection<string> lost)
    {
        if (found.Others.SelectMany(f => f.Fields.Values).SelectMany(v => v).Any(v => v.Seen[state.Computer] > state.Edits))
        {
            return true;
        }

        foreach (var own in found.Own.Values.Concat(found.OwnCopies))
        {
            if (own.File is not { } file)
            {
                continue;
            }

            var known = state.Published.GetValueOrDefault(file.Part, []);
            if (known.Any(p => p.Hash == own.Publication) || (lost.Contains(file.Part) && file.Edits <= state.Edits))
            {
                continue;
            }

            // Not one of the publications remembered. Only one older than all of those can still be this computer's.
            if (known.Count < PlacementSyncState.PublicationsKept || file.Edits > known[0].Edits || records.Copy().Merge(file.Fields))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<FolderContents?> ReadFolderAsync(string folder, PlacementSyncState state, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var found = new FolderContents();
        try
        {
            if (!Directory.Exists(folder))
            {
                return null;
            }

            var root = new DirectoryInfo(SyncPathService.GetAdmissionsPlacementDirectoryPath(folder));
            if (!root.Exists)
            {
                return found;
            }

            if (root.LinkTarget is not null)
            {
                return null;
            }

            foreach (var directory in root.GetDirectories().Where(d => PlacementSyncFileFormat.IsComputer(d.Name) && d.LinkTarget is null)
                         .OrderBy(d => d.Name == state.Computer ? 0 : 1).ThenBy(d => d.Name, StringComparer.Ordinal).Take(PlacementSyncFileFormat.MaxComputers))
            {
                var isOwn = directory.Name == state.Computer;
                foreach (var file in directory.GetFiles("*.json").Where(f => f.Extension == ".json").OrderBy(f => f.Name, StringComparer.Ordinal).Take(MaxFilesPerComputer))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var part = Path.GetFileNameWithoutExtension(file.Name);
                    var isCanonical = PlacementSyncKeys.IsPart(part);
                    var name = $"{directory.Name}/{file.Name}";
                    var (status, text) = await ReadTextAsync(file, cancellationToken).ConfigureAwait(false);
                    var publication = text is null ? null : PlacementSyncFileFormat.PublicationOf(text);
                    if (publication is not null)
                    {
                        if (isOwn && isCanonical && state.Published.GetValueOrDefault(part) is [.., var last] && last.Hash == publication)
                        {
                            found.Own[part] = new FoundFile(PlacementSyncFileStatus.Valid, publication, null, text);
                            continue;
                        }

                        if (state.Read.GetValueOrDefault(name) == publication)
                        {
                            found.Read[name] = publication;
                            continue;
                        }
                    }

                    PlacementSyncFile? content = null;
                    if (text is not null)
                    {
                        (status, content) = PlacementSyncFileFormat.Read(text, directory.Name);
                        if (content is not null && isCanonical && content.Part != part)
                        {
                            (status, content) = (PlacementSyncFileStatus.InvalidValue, null);
                        }
                    }

                    if (isOwn && isCanonical)
                    {
                        found.Own[part] = new FoundFile(status, content is null ? null : publication, content, text);
                    }
                    else if (content is not null)
                    {
                        // Another computer's file, or a copy the cloud service made of any computer's file: one more version of it.
                        found.Others.Add(content);
                        found.Read[name] = publication!;
                        if (isOwn)
                        {
                            found.OwnCopies.Add(new FoundFile(status, publication, content, null));
                        }
                    }

                    if (content is null)
                    {
                        found.Skipped.Add(new PlacementSyncSkippedFile(directory.Name, file.Name, status));
                        _logger?.LogWarning("Placement sync: a file of the folder was skipped ({Status}).", status);
                    }
                }
            }

            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning("Placement sync: the folder could not be read ({ExceptionType}).", ex.GetType().Name);
            return null;
        }
    }

    private static async Task<(PlacementSyncFileStatus Status, string? Text)> ReadTextAsync(FileInfo file, CancellationToken cancellationToken)
    {
        try
        {
            if (file.LinkTarget is not null || file.Length > PlacementSyncFileFormat.MaxFileBytes)
            {
                return (PlacementSyncFileStatus.TooLarge, null);
            }

            await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var reader = new StreamReader(stream, StrictUtf8);
            return (PlacementSyncFileStatus.Valid, await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (DecoderFallbackException)
        {
            return (PlacementSyncFileStatus.Malformed, null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (PlacementSyncFileStatus.Missing, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (PlacementSyncFileStatus.Inaccessible, null);
        }
    }

    private async Task<(PlacementSyncStatus Status, PlacementSyncState? State)> LoadStateAsync(CancellationToken cancellationToken)
    {
        var (found, text) = await ReadTextAsync(new FileInfo(StatePath), cancellationToken).ConfigureAwait(false);
        var (status, state) = text is not null ? PlacementSyncStateFormat.Read(text) : (PlacementFileStatus.Malformed, null);
        if (state is not null || (text is null && found == PlacementSyncFileStatus.Missing))
        {
            return (PlacementSyncStatus.Completed, state ?? PlacementSyncState.New());
        }

        // Damaged: kept aside. Which edits it had numbered can't be known, so this computer starts again with a new reference.
        return status == PlacementFileStatus.Malformed && found != PlacementSyncFileStatus.Inaccessible && SetAside(StatePath)
            ? (PlacementSyncStatus.Completed, PlacementSyncState.New())
            : (PlacementSyncStatus.StateUnreadable, null);
    }

    /// <summary>The records, with the parts that were lost: those start from this computer's own published file.</summary>
    private async Task<(PlacementSyncStatus Status, PlacementSyncRecords? Records, IReadOnlyCollection<string> Lost)> LoadRecordsAsync(PlacementSyncState state, CancellationToken cancellationToken)
    {
        var fields = new List<KeyValuePair<string, PlacementSyncField>>();
        var lost = new List<string>();
        foreach (var part in state.Parts)
        {
            var path = PartPath(state, part);
            var (found, text) = await ReadTextAsync(new FileInfo(path), cancellationToken).ConfigureAwait(false);
            var (status, read) = text is not null ? PlacementSyncStateFormat.ReadPart(text, part) : (PlacementFileStatus.Malformed, null);
            if (read is not null)
            {
                fields.AddRange(read);
            }
            else if (found == PlacementSyncFileStatus.Missing || (status == PlacementFileStatus.Malformed && found != PlacementSyncFileStatus.Inaccessible && SetAside(path)))
            {
                lost.Add(part);
            }
            else
            {
                return (PlacementSyncStatus.StateUnreadable, null, []);
            }
        }

        return (PlacementSyncStatus.Completed, new PlacementSyncRecords(fields), lost);
    }

    private string PartPath(PlacementSyncState state, string part) => Path.Combine(_stateDirectory, state.Computer, part + ".json");

    private Task SaveStateAsync(PlacementSyncState state, CancellationToken cancellationToken) => WriteAsync(StatePath, PlacementSyncStateFormat.Write(state), cancellationToken);

    /// <summary>
    /// Phase 43D4A: the part about people is written under the roster's lock, so an open conflict can't appear between the check of an
    /// Admissions One entry and its save.
    /// </summary>
    private async Task SavePartsAsync(PlacementSyncState state, PlacementSyncRecords records, CancellationToken cancellationToken, bool isRosterHeld = false)
    {
        var byPart = records.ChangedParts.Count == 0 ? null : records.Fields.ToLookup(f => PlacementSyncKeys.PartOf(f.Key), StringComparer.Ordinal);
        foreach (var part in records.ChangedParts.Order(StringComparer.Ordinal).ToArray())
        {
            using (part == PlacementSyncKeys.SetupPart && !isRosterHeld ? await _roster.LockAsync(cancellationToken).ConfigureAwait(false) : null)
            {
                await WriteAsync(PartPath(state, part), PlacementSyncStateFormat.WritePart(part, byPart![part]), cancellationToken).ConfigureAwait(false);
            }

            records.ChangedParts.Remove(part);
        }
    }

    private Task WriteAsync(string path, string text, CancellationToken cancellationToken) =>
        AtomicFileWriter.WriteAsync(path, StrictUtf8.GetBytes(text), WriteFaults, cancellationToken, replace: Replace);

    private static async Task<bool> TrySaveAsync(Func<Task> save)
    {
        try
        {
            await save().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            return false;
        }
    }

    private static bool SetAside(string path)
    {
        try
        {
            File.Move(path, $"{path}.damaged-{Guid.NewGuid():N}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Temporary files of a write that was cut off. Only this computer writes these files, and only during a pass, whose lock is held.
    /// Said in the log once per run; the next pass tries again, once.
    /// </summary>
    private void RemoveUnfinished(string directory, Func<string, bool> isOurs)
    {
        if (PlacementTemporaryFiles.Find(directory, isOurs) is { Count: > 0 } found && PlacementTemporaryFiles.Remove(found, _saidLeftovers ? null : _logger) > 0)
        {
            _saidLeftovers = true;
        }
    }

    private static bool IsPartFile(string name) => name.EndsWith(".json", StringComparison.Ordinal) && PlacementSyncKeys.IsPart(name[..^5]);

    private static string HashOf(IEnumerable<string> lines) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));

    private sealed record FoundFile(PlacementSyncFileStatus Status, string? Publication, PlacementSyncFile? File, string? Text);

    private sealed class FolderContents
    {
        /// <summary>This computer's own files by part. The latest publication is recognized without reading it in full (no <c>File</c>).</summary>
        public Dictionary<string, FoundFile> Own { get; } = new(StringComparer.Ordinal);

        public List<FoundFile> OwnCopies { get; } = [];

        public List<PlacementSyncFile> Others { get; } = [];

        public List<PlacementSyncSkippedFile> Skipped { get; } = [];

        public Dictionary<string, string> Read { get; } = new(StringComparer.Ordinal);
    }
}
