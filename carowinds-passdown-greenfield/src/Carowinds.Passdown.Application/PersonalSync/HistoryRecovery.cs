using Carowinds.Passdown.Application.Finalization;

namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>
/// Notices that this computer's database was lost or replaced by an older copy, and says for which dates a finalized record may still come back
/// from the sync folder. Those dates aren't finalized automatically: the copy would take the place of the original in History.
/// The sync settings, which are a file of their own, remember when the sync last noted anything about finalized records. A database that knows
/// only of earlier times isn't the one that noted it. Edits don't count there, so work done before the first sync can't hide it.
/// </summary>
public static class HistoryRecovery
{
    /// <summary>The settings, with <see cref="SyncConfiguration.RecoverUntilUtc"/> set and stored if a loss is noticed now.</summary>
    /// <param name="isSync">
    /// Only a sync ends <see cref="SyncConfiguration.OwnFilesMayBeDeleted"/>, whoever noticed the loss. The finalization can read the database in the
    /// middle of a folder change and take that for one.
    /// </param>
    public static async Task<SyncConfiguration> NoteLossAsync(
        ISyncConfigurationStore settings, ISyncEntityStateRepository states, DateTimeOffset now, bool isSync, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // The database first: a sync that is just taking records back has noted the loss before the first of them.
        var here = await NewestStateAsync(states, cancellationToken).ConfigureAwait(false);
        var current = await settings.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!current.PersonalSyncEnabled || current.LastKnownSyncSpaceId is null || Until(current) is not { } until)
        {
            return current;
        }

        var isNewDatabase = isSync && here == DateTimeOffset.MinValue;
        if (current.RecoverUntilUtc >= until && !(isNewDatabase && current.OwnFilesMayBeDeleted))
        {
            return current;
        }

        try
        {
            return await settings.UpdateAsync(
                latest => latest with { RecoverUntilUtc = until, OwnFilesMayBeDeleted = latest.OwnFilesMayBeDeleted && !isNewDatabase },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return current with { RecoverUntilUtc = until }; // noticed again next time
        }

        // Settings of RC.17 and earlier have no time. There, a database that knows of no finalized record at all may be a new one.
        DateTimeOffset? Until(SyncConfiguration configuration) =>
            configuration.NewestHistoryStateUtc is { } known ? here < known ? known : null
            : here == DateTimeOffset.MinValue ? configuration.RecoverUntilUtc ?? now
            : null;
    }

    /// <summary>When the sync last noted something about a finalized record in this database; the smallest time if it never did.</summary>
    public static async Task<DateTimeOffset> NewestStateAsync(ISyncEntityStateRepository states, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(states);
        return (await states.ListByTypeAsync(SyncEntityType.FinalizedPassdown, cancellationToken).ConfigureAwait(false))
            .Select(state => state.UpdatedAtUtc).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
    }

    /// <summary>Whether the original of this date may still come back. Later dates can't have been in the folder and are finalized as always.</summary>
    public static bool MayComeBack(SyncConfiguration configuration, DateOnly passdownDate)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration is { PersonalSyncEnabled: true }
            && (FinalizationEligibility.EligibleForFinalizationAt(passdownDate) <= configuration.RecoverUntilUtc || configuration.RecoverDates?.Contains(passdownDate) == true);
    }

    /// <summary>After a complete sync: only the dates remain whose files were seen in the folder and whose record still isn't here.</summary>
    /// <param name="notHere">The dates of all files known to be, or to have been, in the folder without a record here.</param>
    public static SyncConfiguration AfterSync(SyncConfiguration configuration, IEnumerable<DateOnly> notHere, DateTimeOffset newestState)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var dates = notHere.Where(date => MayComeBack(configuration, date)).Distinct().Order().ToList();
        return configuration with { NewestHistoryStateUtc = newestState, RecoverUntilUtc = null, RecoverDates = dates.Count == 0 ? null : dates };
    }
}
