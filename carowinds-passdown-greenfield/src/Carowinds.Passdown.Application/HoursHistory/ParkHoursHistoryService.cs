using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Application.HoursHistory;

public enum ParkHoursHistoryState
{
    /// <summary>This computer kept no record for the date: whether the hours changed isn't known.</summary>
    NotRecorded,

    /// <summary>The date was first seen after it was over: earlier hours aren't known.</summary>
    FirstSeenAfterwards,

    /// <summary>One version was seen since <see cref="ParkHoursDayHistory.Since"/>.</summary>
    NoChangeRecorded,

    Changed,

    /// <summary>There is a record, but it can't be read.</summary>
    Unreadable,
}

/// <summary>What this computer knows about changes of one date's official hours. Never a statement about other computers or the time before.</summary>
public sealed record ParkHoursDayHistory(DateOnly Date, ParkHoursHistoryState State, ParkHoursChange? Change = null, DateTimeOffset? Since = null);

/// <param name="Changes">Newest date first.</param>
/// <param name="RecordingSince">When this computer began to record changes; null while it has recorded nothing.</param>
public sealed record ParkHoursChangesOverview(IReadOnlyList<ParkHoursChange> Changes, DateTimeOffset? RecordingSince, bool HasUnreadable);

public interface IParkHoursHistoryService
{
    /// <summary>One entry for every date of the range. Local only.</summary>
    Task<IReadOnlyDictionary<DateOnly, ParkHoursDayHistory>> GetRangeAsync(DateOnly start, DateOnly endInclusive, CancellationToken cancellationToken = default);

    Task<ParkHoursChangesOverview> GetChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Joins the recorded versions, the current official row and the changes known from before recording began. Reads only.</summary>
public sealed class ParkHoursHistoryService(IParkHoursHistoryRepository history, IDatedResultRepository datedResults) : IParkHoursHistoryService
{
    public async Task<IReadOnlyDictionary<DateOnly, ParkHoursDayHistory>> GetRangeAsync(DateOnly start, DateOnly endInclusive, CancellationToken cancellationToken = default)
    {
        var rows = (await datedResults.GetByCategoryAndDateRangeAsync(SourceCategory.ParkHours, start, endInclusive, cancellationToken).ConfigureAwait(false))
            .ToDictionary(row => row.Key.Date);
        var stored = (await history.GetRangeAsync(start, endInclusive, cancellationToken).ConfigureAwait(false)).ToDictionary(item => item.Date);
        var known = KnownParkHoursChanges.All.ToDictionary(change => change.Date);

        var result = new Dictionary<DateOnly, ParkHoursDayHistory>();
        for (var date = start; date <= endInclusive; date = date.AddDays(1))
        {
            var own = Describe(date, stored.GetValueOrDefault(date), rows.GetValueOrDefault(date));
            result[date] = known.TryGetValue(date, out var change) && (own.Change is null || own.Change.Revised == change.Revised)
                // Versions this computer saw itself, with their times, are better evidence than the comparison made afterwards.
                ? new ParkHoursDayHistory(date, ParkHoursHistoryState.Changed, own.Change is null ? change : change with { Versions = own.Change.Versions, FirstHours = FirstHoursSource.Observed }, own.Since)
                : own;
        }

        return result;
    }

    public async Task<ParkHoursChangesOverview> GetChangesAsync(CancellationToken cancellationToken = default)
    {
        var stored = await history.GetRangeAsync(DateOnly.MinValue, DateOnly.MaxValue, cancellationToken).ConfigureAwait(false);
        var dates = stored.Select(item => item.Date).Concat(KnownParkHoursChanges.All.Select(change => change.Date)).ToList();
        var days = await GetRangeAsync(dates.Min(), dates.Max(), cancellationToken).ConfigureAwait(false);
        var records = stored.Where(item => item.Record is not null).Select(item => item.Record!.RecordingSince).ToList();
        return new ParkHoursChangesOverview(
            days.Values.Where(day => day.Change is not null).Select(day => day.Change!).OrderByDescending(change => change.Date).ToList(),
            records.Count == 0 ? null : records.Min(),
            stored.Any(item => item.Record is null || item.Record.HasUnreadablePast));
    }

    private static ParkHoursDayHistory Describe(DateOnly date, StoredParkHoursRecord? stored, DatedResultRecord? row)
    {
        if (stored is null)
        {
            return new ParkHoursDayHistory(date, ParkHoursHistoryState.NotRecorded);
        }

        if (stored.Record is not { } record)
        {
            return new ParkHoursDayHistory(date, ParkHoursHistoryState.Unreadable);
        }

        // The official row holds when the current hours were last confirmed, and hours an earlier application version wrote without recording.
        if (row?.SuccessEvidence is { } success)
        {
            record = record.With(PublishedHours.From(success.Status, row.SuccessPayloadJson), success.TimeChecked, ignoreOlder: true);
        }

        var since = record.Seen[0].FirstSeenAt;
        return ParkHoursChange.From(record) is { } change
            ? new ParkHoursDayHistory(date, ParkHoursHistoryState.Changed, change, since)
            : new ParkHoursDayHistory(date, record.HasUnreadablePast ? ParkHoursHistoryState.Unreadable
                : ParkHoursChange.EasternDate(since) > date ? ParkHoursHistoryState.FirstSeenAfterwards
                : ParkHoursHistoryState.NoChangeRecorded, Since: since);
    }
}
