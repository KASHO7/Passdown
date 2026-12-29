using Carowinds.Passdown.Application.Placement;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D3A: <see cref="IPlacementRestoreRecovery"/> for the ordinary Placement screens. It only looks for, and finishes, a restore
/// that was started; it can't compare, share or start anything, and it doesn't turn synchronization on.
/// </summary>
/// <param name="stateDirectory">Where the note of an unfinished restore is.</param>
/// <param name="finish">Finishes it; only made when there is one.</param>
public sealed class PlacementRestoreRecovery(string stateDirectory, Func<bool, CancellationToken, Task<PlacementRestoreStatus>> finish) : IPlacementRestoreRecovery
{
    private readonly PlacementRestoreMarker _marker = new(stateDirectory);

    public static string DefaultStateDirectory { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "placement-sync-state");

    public static string DefaultBackupDirectory { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "placement-backups");

    /// <summary>Over the files the app uses. What finishes a restore is made only when there is one.</summary>
    public static PlacementRestoreRecovery ForThisUser(ILoggerFactory? loggers = null) => Over(
        FilePlacementStore.DefaultPath, FilePlacementRulesStore.DefaultPath, FileAdmissionsRosterStore.DefaultPath, FilePlacementRecoveryStore.DefaultDirectory, DefaultStateDirectory, DefaultBackupDirectory, loggers);

    internal static PlacementRestoreRecovery Over(string placement, string rules, string roster, string recoveryDirectory, string stateDirectory, string backupDirectory, ILoggerFactory? loggers = null) =>
        new(stateDirectory, (startAgain, stop) => new PlacementSyncWorkflow(
            new FilePlacementStore(placement), new FilePlacementRulesStore(rules), new FileAdmissionsRosterStore(roster), recoveryDirectory, stateDirectory, backupDirectory,
            logger: loggers?.CreateLogger<PlacementSyncWorkflow>()).FinishRestoreAsync(startAgain, stop));

    public PlacementRestoreState Check() => _marker.State;

    public Task<PlacementRestoreStatus> FinishAsync(bool startAgain = false, CancellationToken cancellationToken = default) => Task.Run(() => finish(startAgain, cancellationToken), cancellationToken);
}
