using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>Phase 43D4A: reads the setup part, one month's part and the saved date; nothing else, and never the whole history.</summary>
public sealed class PlacementSyncDateIssueReader(PlacementSyncRecordReader records, IPlacementStore placement) : IPlacementSyncDateIssues
{
    public async Task<PlacementSyncDateIssues> LoadAsync(DateOnly date, CancellationToken cancellationToken = default)
    {
        var month = PlacementSyncKeys.PartOf(PlacementSyncKeys.Day(date, PlacementField.Breaker(0), string.Empty));
        if (await records.ReadAsync([PlacementSyncKeys.SetupPart, month], cancellationToken).ConfigureAwait(false) is not var (state, fields))
        {
            return PlacementSyncDateIssues.None;
        }

        var saved = await placement.LoadDayAsync(date, cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => PlacementSyncDateConflicts.On(date, new PlacementSyncRecords(fields), saved, new PlacementSyncIds(state.Ids)), cancellationToken).ConfigureAwait(false);
    }
}
