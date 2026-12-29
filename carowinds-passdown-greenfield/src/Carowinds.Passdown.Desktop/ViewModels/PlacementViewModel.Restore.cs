using Carowinds.Passdown.Application.Placement;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 43D3A: putting a backup back was interrupted, so the placement, rules and roster files may not belong together. Placement says
/// so instead of showing them, changes nothing, and offers to finish. It doesn't matter here whether Placement is synchronized.
/// </summary>
public sealed partial class PlacementViewModel
{
    private const string RestoreBlocks = "A backup is only partly restored. Finish restoring first; nothing was changed.";

    private readonly IPlacementRestoreRecovery? _restore;
    private bool _restoreStartsAgain;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingPlacement), nameof(IsDayEditing), nameof(IsWeekEditing), nameof(IsOverviewShown), nameof(IsInsightsShown), nameof(IsDayPreviewShown), nameof(IsRosterPanelShown), nameof(IsRosterPanelCommandAvailable), nameof(CanFinishRestore))]
    public partial bool IsRestoreUnfinished { get; private set; }

    [ObservableProperty]
    public partial string? RestoreText { get; private set; }

    [ObservableProperty]
    public partial string RestoreActionText { get; private set; } = "Finish restoring";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFinishRestore))]
    public partial bool IsRestoring { get; private set; }

    private bool _restoreIsKnown;

    public bool CanFinishRestore => IsRestoreUnfinished && _restoreIsKnown && !IsRestoring;

    /// <summary>Looks again each time: a restore can be interrupted, or finished elsewhere, while the app is open.</summary>
    private bool CheckRestore()
    {
        var state = _restore?.Check() ?? PlacementRestoreState.None;
        _restoreIsKnown = state != PlacementRestoreState.UnfinishedUnknown;
        if (state != PlacementRestoreState.None && !_restoreStartsAgain)
        {
            RestoreText = "Putting a placement backup back was interrupted. Placements, the roster, locations and rules on this computer may be partly from the backup and partly from before, so they aren't shown yet. Nothing is missing: what was there before is saved in another backup, and entries that weren't saved are kept."
                + (_restoreIsKnown ? string.Empty : " Which backup it was can't be read, so it has to be chosen again in the list of placement backups.");
            RestoreActionText = "Finish restoring";
        }

        IsRestoreUnfinished = state != PlacementRestoreState.None;
        OnPropertyChanged(nameof(CanFinishRestore));
        return IsRestoreUnfinished;
    }

    private bool IsBlockedByRestore()
    {
        if (!CheckRestore())
        {
            return false;
        }

        SetStatus(RestoreBlocks, isError: true);
        return true;
    }

    [RelayCommand]
    private async Task FinishRestoreAsync()
    {
        if (_restore is null || IsRestoring)
        {
            return;
        }

        IsRestoring = true;
        StatusMessage = null;
        PlacementRestoreStatus status;
        try
        {
            status = await _restore.FinishAsync(_restoreStartsAgain).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError("The placement restore could not be finished ({ExceptionType}).", ex.GetType().Name);
            status = PlacementRestoreStatus.Interrupted;
        }
        finally
        {
            IsRestoring = false;
        }

        _restoreStartsAgain = status == PlacementRestoreStatus.ChangedMeanwhile;
        if (_restoreStartsAgain)
        {
            RestoreText = "Placement was changed after the restore was interrupted, so nothing was replaced. Restoring again puts the whole backup back and replaces those changes too. They are saved in a backup first.";
            RestoreActionText = "Back up and restore again";
        }

        if (CheckRestore() || status is not (PlacementRestoreStatus.Restored or PlacementRestoreStatus.NothingToFinish))
        {
            if (!_restoreStartsAgain)
            {
                SetStatus(status switch
                {
                    PlacementRestoreStatus.Busy => "Placement is in use in another window. Try again in a moment.",
                    PlacementRestoreStatus.BackupUnusable => "That backup is damaged or gone, so it can't be finished with it. Open Placement backups to choose another one; if there is none, the files on this computer can be checked there.",
                    PlacementRestoreStatus.BackupFailed => "What is there now couldn't be backed up first, so nothing was changed. Make sure this computer has free space.",
                    _ => "A file was in use, so the restore still isn't finished. Try again.",
                }, isError: true);
            }

            return;
        }

        if (_roster is not null)
        {
            await _roster.ReloadAsync().ConfigureAwait(true);
        }

        await ActivateAsync().ConfigureAwait(true);
        if (!HasStatusMessage)
        {
            SetStatus("The backup is completely restored.", isError: false);
        }
    }
}
