using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D3: <see cref="IPlacementSyncWorkflow"/> over the engine and the local backups. A confirmed first synchronization needs no note of
/// its own: the state holds the confirmation and whether the first pass was finished, so any later pass continues it. A restore has
/// one (<see cref="PlacementRestoreMarker"/>), because it replaces three files. Everything that changes something holds the engine's pass lock.
/// Made and owned by the app's <see cref="IPlacementSyncCoordinator"/>.
/// </summary>
public sealed class PlacementSyncWorkflow : IPlacementSyncWorkflow
{
    private readonly PlacementSyncEngine _engine;
    private readonly FilePlacementBackupStore _backups;
    private readonly ILogger<PlacementSyncWorkflow>? _logger;

    /// <param name="recoveryDirectory">Where unsaved entries are kept.</param>
    /// <param name="stateDirectory">The engine's state. Local app data, never inside a synchronized folder.</param>
    /// <param name="backupDirectory">Local app data, never inside a synchronized folder.</param>
    public PlacementSyncWorkflow(
        FilePlacementStore placement,
        FilePlacementRulesStore rules,
        FileAdmissionsRosterStore roster,
        string recoveryDirectory,
        string stateDirectory,
        string backupDirectory,
        IPlacementSyncPendingEntries? pending = null,
        TimeProvider? time = null,
        ILogger<PlacementSyncWorkflow>? logger = null,
        ILogger<PlacementSyncEngine>? engineLogger = null)
    {
        _engine = new PlacementSyncEngine(placement, rules, roster, recoveryDirectory, stateDirectory, pending, time, engineLogger);
        _backups = new FilePlacementBackupStore(backupDirectory, placement, rules, roster, stateDirectory, recoveryDirectory, time ?? TimeProvider.System, logger);
        _logger = logger;
        _engine.BeforeCombining = async stop =>
        {
            if (await _backups.CreateAsync(PlacementBackupReason.Locations, allowUnreadable: false, stop).ConfigureAwait(false) is not { } made)
            {
                return false;
            }

            _combined = made;
            _backups.RemoveOld(await NeededAsync(stop, made).ConfigureAwait(false));
            return true;
        };
    }

    private PlacementRestoreMarker Marker => _engine.RestoreMarker;

    /// <summary>The backup the last combining pass made.</summary>
    private string? _combined;

    /// <summary>For tests and the developer check.</summary>
    internal PlacementSyncEngine Engine => _engine;

    internal FilePlacementBackupStore Backups => _backups;

    /// <summary>For tests: called at each step of a restore that a stop could follow.</summary>
    internal Action<string>? At { get; set; }

    public async Task<PlacementSyncSituation> LookAsync(string folder, CancellationToken cancellationToken = default)
    {
        var (status, state, destination) = await _engine.LookAsync(folder, cancellationToken).ConfigureAwait(false);
        var unfinished = Marker.State switch
        {
            PlacementRestoreState.Unfinished => PlacementSyncUnfinished.Restore,
            PlacementRestoreState.UnfinishedUnknown => PlacementSyncUnfinished.RestoreUnknown,
            _ => state is { IsJoined: true, Destination.IsFinished: false } ? PlacementSyncUnfinished.FirstSync : PlacementSyncUnfinished.None,
        };
        var conflicts = state is { IsJoined: true } ? (await _engine.GetConflictsAsync(cancellationToken).ConfigureAwait(false))?.Count : 0;
        return new PlacementSyncSituation(
            status, destination, state is { IsJoined: true }, unfinished, conflicts, unfinished is PlacementSyncUnfinished.Restore or PlacementSyncUnfinished.RestoreUnknown && _backups.HasNoUsable());
    }

    public Task<PlacementSyncPreview> CompareAsync(string folder, IReadOnlyList<PlacementSyncSamePlace>? samePlaces = null, CancellationToken cancellationToken = default) =>
        _engine.CompareAsync(folder, samePlaces ?? [], cancellationToken);

    public async Task<PlacementSyncConfirmResult> ConfirmAsync(
        PlacementSyncPreview preview, IReadOnlyList<PlacementSyncPreparedDecision>? decisions = null, IProgress<PlacementSyncStep>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var (pass, backup, isJoined) = await _engine.ConfirmAsync(
            preview, (reason, stop) => _backups.CreateAsync(reason, allowUnreadable: false, stop), progress is null ? null : progress.Report, cancellationToken).ConfigureAwait(false);
        if (!isJoined)
        {
            if (backup is not null)
            {
                _backups.Remove(backup); // nothing was changed, so it must not push out an older one
            }

            return new PlacementSyncConfirmResult(pass.Status, pass);
        }

        var (decided, prepared) = (0, decisions?.Count ?? 0);
        if (prepared > 0 && pass.Status is PlacementSyncStatus.Completed or PlacementSyncStatus.Interrupted)
        {
            progress?.Report(PlacementSyncStep.Deciding);
            var open = await _engine.GetConflictsAsync(cancellationToken).ConfigureAwait(false) ?? [];
            var same = decisions!
                .Select(d => (d.Decision, Conflict: open.FirstOrDefault(c => c.Id == d.Shown.Id && c.Kind == d.Shown.Kind && Choices(c).SequenceEqual(Choices(d.Shown)))))
                .Where(d => d.Conflict is not null)
                .Select(d => (d.Conflict!.Id, d.Conflict.Token, d.Decision))
                .ToArray();
            if (same.Length > 0)
            {
                (var result, decided) = await _engine.DecideAllAsync(preview.Destination.Folder, same, cancellationToken).ConfigureAwait(false);
                pass = result with { Received = pass.Received + result.Received, Published = pass.Published + result.Published };
            }
        }

        if (pass.Status == PlacementSyncStatus.Completed)
        {
            _backups.RemoveOld(await NeededAsync(cancellationToken, backup!).ConfigureAwait(false));
            _engine.RemoveEarlierRecords();
        }

        return new PlacementSyncConfirmResult(pass.Status, pass, backup, decided, prepared - decided);

        // The versions differ from the preview's, because this computer's number was not given out yet then.
        static IEnumerable<(string, string)> Choices(PlacementSyncConflict conflict) => conflict.Candidates.Select(c => (c.Key, c.Value));
    }

    public Task<PlacementSyncPassResult> FinishAsync(string folder, string? confirmedManyDates = null, CancellationToken cancellationToken = default) =>
        _engine.SyncAsync(folder, confirmedManyDates, cancellationToken);

    public async Task<PlacementSyncConfirmResult> CombineAsync(string folder, PlacementSyncPlaceMerge merge, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(merge);
        _combined = null;
        var (result, isCombined) = await _engine.CombineAsync(folder, merge, cancellationToken).ConfigureAwait(false);
        return new PlacementSyncConfirmResult(result.Status, result, isCombined ? _combined : null);
    }

    public Task<PlacementSyncReview?> GetReviewAsync(CancellationToken cancellationToken = default) => _engine.GetReviewAsync(cancellationToken);

    public Task<bool> MarkShownAsync(IReadOnlyCollection<(string Id, string Token)> conflicts, CancellationToken cancellationToken = default) => _engine.MarkShownAsync(conflicts, cancellationToken);

    public Task<PlacementSyncDecisionResult> DecideAsync(string folder, PlacementSyncConflict conflict, PlacementSyncDecision decision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        return _engine.DecideAsync(folder, conflict.Id, conflict.Token, decision, cancellationToken);
    }

    public Task<IReadOnlyList<PlacementSyncBackup>> ListBackupsAsync(CancellationToken cancellationToken = default) =>
        Task.Run(async () => _backups.List(await NeededAsync(cancellationToken).ConfigureAwait(false)), cancellationToken);

    public Task<bool> HasNoUsableBackupAsync(CancellationToken cancellationToken = default) => Task.Run(_backups.HasNoUsable, cancellationToken);

    /// <summary>The backups an unfinished restore or first synchronization still needs, and <paramref name="also"/>.</summary>
    private async Task<IReadOnlyCollection<string>> NeededAsync(CancellationToken cancellationToken, params string[] also)
    {
        var needed = also.ToHashSet(StringComparer.Ordinal);
        if (Marker.Read().Note is { } note)
        {
            needed.UnionWith([note.Backup, note.Safety]);
        }

        if (Marker.Exists)
        {
            needed.UnionWith(_backups.PreservedIds()); // Phase 43D4A: none is given up while a restore is unfinished
        }

        if ((await _engine.LoadHeldStateAsync(cancellationToken).ConfigureAwait(false)).State is { IsJoined: true, Destination: { IsFinished: false } joined })
        {
            needed.Add(joined.Backup);
        }

        return needed;
    }

    public async Task<PlacementRestoreStatus> RestoreAsync(string backup, CancellationToken cancellationToken = default)
    {
        using var turn = await PlacementFileLock.AcquireAsync(_engine.StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        return turn is null ? PlacementRestoreStatus.Busy : await RestoreHeldAsync(backup, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PlacementRestoreStatus> FinishRestoreAsync(bool startAgain = false, CancellationToken cancellationToken = default)
    {
        using var turn = await PlacementFileLock.AcquireAsync(_engine.StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        if (turn is null)
        {
            return PlacementRestoreStatus.Busy;
        }

        if (Marker.Read().Note is not { } note)
        {
            return PlacementRestoreStatus.NothingToFinish;
        }

        if (startAgain)
        {
            return await RestoreHeldAsync(note.Backup, cancellationToken).ConfigureAwait(false);
        }

        return await _backups.ReadAsync(note.Backup, cancellationToken).ConfigureAwait(false) is { } content
            ? await WriteRestoreAsync(note, content, cancellationToken).ConfigureAwait(false)
            : PlacementRestoreStatus.BackupUnusable;
    }

    /// <summary>
    /// Phase 43D4A (owner decision 3, 2026-12-20). The copy comes first and is what is checked. Files that can each be read are not enough: only
    /// three files that were together before are one saved state, and only a backup's description, written with all of them held, says that.
    /// </summary>
    public async Task<PlacementCurrentData> CheckCurrentDataAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await PlacementFileLock.AcquireAsync(_engine.StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        if (turn is null)
        {
            return new PlacementCurrentData(PlacementCurrentDataStatus.Busy);
        }

        if (!Marker.Exists)
        {
            return new PlacementCurrentData(PlacementCurrentDataStatus.NothingToFinish);
        }

        if (!_backups.HasNoUsable())
        {
            return new PlacementCurrentData(PlacementCurrentDataStatus.BackupAvailable);
        }

        if (await _backups.PreserveAsync(cancellationToken).ConfigureAwait(false) is not { } copy)
        {
            return new PlacementCurrentData(PlacementCurrentDataStatus.NotPreserved);
        }

        At?.Invoke("Preserved");
        var found = await ExamineAsync(copy, cancellationToken).ConfigureAwait(false);
        At?.Invoke("Examined");
        _logger?.LogInformation("The current placement files were copied and checked without a usable backup: {Status}.", found.Status);
        return found;
    }

    private async Task<PlacementCurrentData> ExamineAsync(string copy, CancellationToken cancellationToken)
    {
        var found = await _backups.ExamineAsync(copy, cancellationToken).ConfigureAwait(false);
        return found with
        {
            Status = found.Files.Any(f => f.Status is not (PlacementFileStatus.Valid or PlacementFileStatus.Missing)) ? PlacementCurrentDataStatus.NotValid
                : _backups.SameStateAs(copy) is null ? PlacementCurrentDataStatus.NotConsistent
                : !_backups.HasKnownState(copy) ? PlacementCurrentDataStatus.NeedsHelp
                : PlacementCurrentDataStatus.Ready,
        };
    }

    /// <summary>
    /// Synchronization's record starts again first, then the note of the unfinished restore goes: until it does, the restore is unfinished and
    /// all of this can be done again. No Placement file and no unsaved entry is written or removed.
    /// </summary>
    public async Task<PlacementRestoreStatus> KeepCurrentDataAsync(string token, CancellationToken cancellationToken = default)
    {
        using var turn = await PlacementFileLock.AcquireAsync(_engine.StatePath, PlacementFileLock.WriteWait, cancellationToken).ConfigureAwait(false);
        if (turn is null)
        {
            return PlacementRestoreStatus.Busy;
        }

        if (!Marker.Exists)
        {
            return PlacementRestoreStatus.NothingToFinish;
        }

        try
        {
            if (!_backups.HasNoUsable() || !_backups.IsPreserved(token)
                || (await ExamineAsync(token, cancellationToken).ConfigureAwait(false)).Status != PlacementCurrentDataStatus.Ready
                || _backups.SameStateAs(token) is not { } saved || _backups.HashesOf(token) is not { } copied
                || (await _engine.LoadHeldStateAsync(cancellationToken).ConfigureAwait(false)).State is not { } state)
            {
                return PlacementRestoreStatus.ChangedMeanwhile;
            }

            var ids = IdsAfter(state, _backups.StateIn(saved) ?? state);
            if (state.IsJoined || state.Parts.Count > 0)
            {
                await _engine.SaveHeldStateAsync(state.StartAgain(ids), cancellationToken).ConfigureAwait(false);
            }
            else if (!ids.OrderBy(i => i.Key, StringComparer.Ordinal).SequenceEqual(state.Ids.OrderBy(i => i.Key, StringComparer.Ordinal)))
            {
                await _engine.SaveHeldStateAsync(state with { Ids = ids }, cancellationToken).ConfigureAwait(false);
            }

            At?.Invoke("SyncStopped");
            using var files = await _backups.LockLocalFilesAsync(cancellationToken).ConfigureAwait(false);
            if (files is null)
            {
                return PlacementRestoreStatus.Interrupted;
            }

            foreach (var (path, hash) in copied)
            {
                if ((File.Exists(path) ? FilePlacementBackupStore.HashOf(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)) : null) != hash)
                {
                    return PlacementRestoreStatus.ChangedMeanwhile;
                }
            }

            At?.Invoke("Checked");
            Marker.Remove();
            At?.Invoke("Done");
            _backups.RemoveOld([token]);
            _logger?.LogInformation("The current placement files were kept: they are one saved state. Synchronization stays off.");
            return PlacementRestoreStatus.CurrentKept;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning("Keeping the current placement files was interrupted ({ExceptionType}).", ex.GetType().Name);
            return PlacementRestoreStatus.Interrupted;
        }
    }

    private async Task<PlacementRestoreStatus> RestoreHeldAsync(string backup, CancellationToken cancellationToken)
    {
        if (await _backups.ReadAsync(backup, cancellationToken).ConfigureAwait(false) is not { } content)
        {
            return PlacementRestoreStatus.BackupUnusable;
        }

        if ((await _engine.LoadHeldStateAsync(cancellationToken).ConfigureAwait(false)).State is null)
        {
            return PlacementRestoreStatus.StateUnreadable;
        }

        if (await _backups.CreateAsync(PlacementBackupReason.BeforeRestore, allowUnreadable: true, cancellationToken).ConfigureAwait(false) is not { } safety)
        {
            return PlacementRestoreStatus.BackupFailed;
        }

        At?.Invoke("BackedUp");
        var earlier = Marker.Read().Note?.Safety; // what was there before an interrupted attempt, until this one is finished
        var note = new PlacementRestoreNote(1, backup, safety);
        try
        {
            await Marker.WriteAsync(backup, safety, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning("A placement restore could not be started ({ExceptionType}).", ex.GetType().Name);
            return PlacementRestoreStatus.BackupFailed;
        }

        At?.Invoke("Noted");
        _backups.RemoveOld(await NeededAsync(cancellationToken, earlier is null ? [] : [earlier]).ConfigureAwait(false));
        return await WriteRestoreAsync(note, content, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Synchronization off first, then the files. Each file must still be as it was backed up, or already restored; anything else was saved
    /// since an interruption and is not overwritten.
    /// </summary>
    private async Task<PlacementRestoreStatus> WriteRestoreAsync(PlacementRestoreNote note, PlacementBackupContent content, CancellationToken cancellationToken)
    {
        if (_backups.HashesOf(note.Safety) is not { } before)
        {
            return PlacementRestoreStatus.ChangedMeanwhile; // what may be replaced can't be told any more
        }

        try
        {
            if ((await _engine.LoadHeldStateAsync(cancellationToken).ConfigureAwait(false)).State is not { } state)
            {
                return PlacementRestoreStatus.StateUnreadable;
            }

            if (state.IsJoined || state.Parts.Count > 0)
            {
                await _engine.SaveHeldStateAsync(state.StartAgain(IdsAfter(state, content.State)), cancellationToken).ConfigureAwait(false);
            }

            At?.Invoke("SyncStopped");
            using (var turns = await _backups.LockLocalFilesAsync(cancellationToken).ConfigureAwait(false))
            {
                if (turns is null)
                {
                    return PlacementRestoreStatus.Interrupted;
                }

                var todo = new List<(string Path, byte[]? Content)>();
                foreach (var (path, restored) in content.Files)
                {
                    var now = File.Exists(path) ? FilePlacementBackupStore.HashOf(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)) : null;
                    if (now == (restored is null ? null : FilePlacementBackupStore.HashOf(restored)))
                    {
                        continue;
                    }

                    if (now != before[path])
                    {
                        return PlacementRestoreStatus.ChangedMeanwhile;
                    }

                    todo.Add((path, restored));
                }

                foreach (var (path, restored) in todo)
                {
                    if (restored is null)
                    {
                        File.Delete(path); // there was none then; what is here now is in the backup made just before
                    }
                    else
                    {
                        await AtomicFileWriter.WriteBytesAsync(path, restored, cancellationToken).ConfigureAwait(false);
                    }

                    At?.Invoke("FileWritten");
                }
            }

            At?.Invoke("FilesWritten");
            Marker.Remove();
            At?.Invoke("Done");
            _backups.RemoveOld([note.Backup, note.Safety]);
            return PlacementRestoreStatus.Restored;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning("A placement restore was interrupted ({ExceptionType}).", ex.GetType().Name);
            return PlacementRestoreStatus.Interrupted;
        }
    }

    /// <summary>
    /// Which shared id stands for which local one afterwards: as it was in the backup, plus this computer's own names for its older ids.
    /// A decision that two locations are one is not in here; it is in the sync folder and stays in force there.
    /// </summary>
    private static Dictionary<string, string> IdsAfter(PlacementSyncState now, PlacementSyncState? then)
    {
        var ids = new Dictionary<string, string>(then?.Ids ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        foreach (var (local, shared) in now.Ids.Where(p => now.Earlier.Append(now.Computer).Any(c => PlacementSyncKeys.SharedId(p.Key, c) == p.Value)))
        {
            if (!ids.ContainsValue(shared))
            {
                ids.TryAdd(local, shared);
            }
        }

        return ids;
    }
}
