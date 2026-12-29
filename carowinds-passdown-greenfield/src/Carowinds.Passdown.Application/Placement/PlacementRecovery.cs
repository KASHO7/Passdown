namespace Carowinds.Passdown.Application.Placement;

/// <summary>Phase 43D2A: entries an earlier run of the app could not save, and how many of its files could not be read (those are kept as they are).</summary>
public sealed record PlacementRecoveryLoadResult(IReadOnlyList<PlacementDayEdit> Edits, int UnreadableFiles);

/// <summary>
/// Phase 43D2A: keeps typed entries that are not saved yet — a failed save, an undecided conflict, or a name that isn't
/// allowed — on this computer so they survive closing the app. Holds only the fields meant to change, each with the value it
/// replaces; never a whole date. Not used for an ordinary save. Never synchronized; names are never logged.
/// </summary>
public interface IPlacementRecoveryStore
{
    /// <summary>Reads what earlier runs left. Never throws. Their files stay until <see cref="SaveAsync"/> has kept what is still unsaved.</summary>
    Task<PlacementRecoveryLoadResult> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Makes these the kept entries of this run (none removes them). Throws when they can't be written.</summary>
    Task SaveAsync(IReadOnlyList<PlacementDayEdit> edits, CancellationToken cancellationToken = default);
}
