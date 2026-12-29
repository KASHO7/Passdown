namespace Carowinds.Passdown.Application.Placement.Sync;

public sealed partial class PlacementSyncCoordinator
{
    /// <summary>
    /// The same workflow for the screens, one step at a time with the coordinator's own passes. It adds no other way to do anything: it
    /// takes the turn, notes what came out of it, and keeps the setting in step with what the user confirmed or restored.
    /// </summary>
    private sealed class TurnTakingWorkflow(PlacementSyncCoordinator owner) : IPlacementSyncWorkflow
    {
        private IPlacementSyncWorkflow Inner => owner._workflow;

        public Task<PlacementSyncSituation> LookAsync(string folder, CancellationToken cancellationToken = default) =>
            string.IsNullOrWhiteSpace(folder)
                ? LookAtBackupsAsync(cancellationToken)
                : owner.InTurnAsync(() => Inner.LookAsync(folder, cancellationToken), stop: cancellationToken);

        /// <summary>The backups alone: they are there whatever a running pass waits for.</summary>
        private async Task<PlacementSyncSituation> LookAtBackupsAsync(CancellationToken cancellationToken)
        {
            var restore = owner._restore.Check();
            return new PlacementSyncSituation(
                PlacementSyncStatus.FolderUnavailable,
                new PlacementSyncDestination(PlacementSyncDestinationStatus.Unavailable, null, string.Empty),
                false,
                restore switch
                {
                    PlacementRestoreState.None => PlacementSyncUnfinished.None,
                    PlacementRestoreState.Unfinished => PlacementSyncUnfinished.Restore,
                    _ => PlacementSyncUnfinished.RestoreUnknown,
                },
                null,
                restore != PlacementRestoreState.None && await Inner.HasNoUsableBackupAsync(cancellationToken).ConfigureAwait(false));
        }

        public Task<bool> HasNoUsableBackupAsync(CancellationToken cancellationToken = default) => Inner.HasNoUsableBackupAsync(cancellationToken);

        public Task<PlacementSyncPreview> CompareAsync(string folder, IReadOnlyList<PlacementSyncSamePlace>? samePlaces = null, CancellationToken cancellationToken = default) =>
            owner.InTurnAsync(() => Inner.CompareAsync(folder, samePlaces, cancellationToken), stop: cancellationToken);

        public Task<PlacementSyncConfirmResult> ConfirmAsync(
            PlacementSyncPreview preview, IReadOnlyList<PlacementSyncPreparedDecision>? decisions = null, IProgress<PlacementSyncStep>? progress = null, CancellationToken cancellationToken = default) =>
            owner.InTurnAsync(async () =>
            {
                var saves = Interlocked.Read(ref owner._saves);
                var result = await Inner.ConfirmAsync(preview, decisions, progress, cancellationToken).ConfigureAwait(false);
                if (result is { Backup: not null, Pass: { } pass })
                {
                    if (!await owner.JoinedAsync(preview.Destination.Folder, pass, saves).ConfigureAwait(false))
                    {
                        return result with { Status = PlacementSyncStatus.SettingNotSaved };
                    }
                }

                return result;
            });

        public Task<PlacementSyncPassResult> FinishAsync(string folder, string? confirmedManyDates = null, CancellationToken cancellationToken = default) =>
            owner.InTurnAsync(async () =>
            {
                var saves = Interlocked.Read(ref owner._saves);
                var pass = await Inner.FinishAsync(folder, confirmedManyDates, cancellationToken).ConfigureAwait(false);
                if (pass.Status is PlacementSyncStatus.Completed or PlacementSyncStatus.Interrupted && !owner.IsOnFor(folder))
                {
                    return await owner.JoinedAsync(folder, pass, saves).ConfigureAwait(false) ? pass : pass with { Status = PlacementSyncStatus.SettingNotSaved };
                }

                if (owner.IsOnFor(folder))
                {
                    await owner.NoteAsync(pass, folder, saves, PlacementSyncTrigger.Manual).ConfigureAwait(false);
                }

                return pass;
            });

        public Task<PlacementSyncReview?> GetReviewAsync(CancellationToken cancellationToken = default) => owner.InTurnAsync(() => Inner.GetReviewAsync(cancellationToken), stop: cancellationToken);

        public Task<bool> MarkShownAsync(IReadOnlyCollection<(string Id, string Token)> conflicts, CancellationToken cancellationToken = default) =>
            owner.InTurnAsync(() => Inner.MarkShownAsync(conflicts, cancellationToken));

        public Task<PlacementSyncDecisionResult> DecideAsync(string folder, PlacementSyncConflict conflict, PlacementSyncDecision decision, CancellationToken cancellationToken = default) =>
            owner.InTurnAsync(async () =>
            {
                if (!owner.IsOnFor(folder))
                {
                    return new PlacementSyncDecisionResult(PlacementSyncDecisionStatus.NotPossibleNow, new PlacementSyncPassResult(PlacementSyncStatus.NotJoined)); // it would publish
                }

                var saves = Interlocked.Read(ref owner._saves);
                var result = await Inner.DecideAsync(folder, conflict, decision, cancellationToken).ConfigureAwait(false);

                // A choice that was refused shared nothing: it is no pass, and what was saved before still waits.
                if (result.Pass is { } pass && (result.Status == PlacementSyncDecisionStatus.Decided || pass.Status != PlacementSyncStatus.Completed))
                {
                    await owner.NoteAsync(pass, folder, saves, PlacementSyncTrigger.Manual).ConfigureAwait(false);
                }

                return result;
            });

        public Task<PlacementSyncConfirmResult> CombineAsync(string folder, PlacementSyncPlaceMerge merge, CancellationToken cancellationToken = default) =>
            owner.InTurnAsync(async () =>
            {
                if (!owner.IsOnFor(folder))
                {
                    return new PlacementSyncConfirmResult(PlacementSyncStatus.NotJoined);
                }

                var saves = Interlocked.Read(ref owner._saves);
                var result = await Inner.CombineAsync(folder, merge, cancellationToken).ConfigureAwait(false);
                if (result.Pass is { Status: not PlacementSyncStatus.ComparisonChanged } pass)
                {
                    await owner.NoteAsync(pass, folder, saves, PlacementSyncTrigger.Manual).ConfigureAwait(false);
                }

                return result;
            });

        public Task<IReadOnlyList<PlacementSyncBackup>> ListBackupsAsync(CancellationToken cancellationToken = default) => Inner.ListBackupsAsync(cancellationToken);

        public Task<PlacementRestoreStatus> RestoreAsync(string backup, CancellationToken cancellationToken = default) =>
            RestoringAsync(() => Inner.RestoreAsync(backup, cancellationToken));

        public Task<PlacementRestoreStatus> FinishRestoreAsync(bool startAgain = false, CancellationToken cancellationToken = default) =>
            RestoringAsync(() => Inner.FinishRestoreAsync(startAgain, cancellationToken));

        public Task<PlacementCurrentData> CheckCurrentDataAsync(CancellationToken cancellationToken = default) => owner.InTurnAsync(async () =>
        {
            if (owner._restore.Check() != PlacementRestoreState.None)
            {
                await owner.TurnOffAsync("by an unfinished restore").ConfigureAwait(false); // it is already, unless saving that failed
            }

            return await Inner.CheckCurrentDataAsync(cancellationToken).ConfigureAwait(false);
        });

        public Task<PlacementRestoreStatus> KeepCurrentDataAsync(string token, CancellationToken cancellationToken = default) => RestoringAsync(async () =>
        {
            await owner.TurnOffAsync("by an unfinished restore").ConfigureAwait(false); // before the restore counts as finished, not only after
            return await Inner.KeepCurrentDataAsync(token, cancellationToken).ConfigureAwait(false);
        });

        private Task<PlacementRestoreStatus> RestoringAsync(Func<Task<PlacementRestoreStatus>> restore) => owner.InTurnAsync(async () =>
        {
            var status = PlacementRestoreStatus.Interrupted;
            try
            {
                return status = await restore().ConfigureAwait(false);
            }
            finally
            {
                if (status is PlacementRestoreStatus.Restored or PlacementRestoreStatus.CurrentKept or PlacementRestoreStatus.Interrupted or PlacementRestoreStatus.ChangedMeanwhile or PlacementRestoreStatus.NothingToFinish)
                {
                    lock (owner._lock)
                    {
                        (owner._last, owner._lastCompleted, owner._conflicts, owner._conflictsToken, owner._isInterrupted) = (null, null, null, null, false);
                    }

                    await owner.TurnOffAsync("by a restore").ConfigureAwait(false);
                    owner.RaiseReceived(null);
                }
                else
                {
                    owner.Publish();
                }
            }
        });
    }

    /// <summary>
    /// This computer and the folder were combined by a confirmation, so it is turned on. Phase 43D4A: when that choice can't be saved it is
    /// not on, and false says so; what was combined stays, and was written here, so it is still shown. The caller has the turn.
    /// </summary>
    private async Task<bool> JoinedAsync(string folder, PlacementSyncPassResult pass, long saves)
    {
        if (await TurnOnAsync(folder, pass.Conflicts).ConfigureAwait(false))
        {
            await NoteAsync(pass, folder, saves, PlacementSyncTrigger.Manual).ConfigureAwait(false);
            return true;
        }

        lock (_lock)
        {
            (_conflicts, _conflictsToken) = (pass.Conflicts, pass.ConflictsToken);
            if (_settings.IsEnabled)
            {
                _last = new PlacementSyncPassResult(PlacementSyncStatus.OtherFolder); // still on for the folder before, which this computer has left
            }
        }

        Publish();
        if (pass.ChangedFields.Count > 0)
        {
            RaiseReceived(pass.ChangedFields);
        }

        return false;
    }

    private bool IsOnFor(string folder)
    {
        lock (_lock)
        {
            return _settings.IsEnabled && _settings.Folder == folder && !_isStopped;
        }
    }
}
