namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>What is still open about one date's placement on this computer.</summary>
/// <param name="Conflicts">Conflicts that affect the date.</param>
/// <param name="SameNames">Pairs of separate locations with one name that both have entries on the date.</param>
public sealed record PlacementSyncDateIssues(int Conflicts, int SameNames)
{
    public static PlacementSyncDateIssues None { get; } = new(0, 0);

    public bool IsNone => this is (0, 0);
}

/// <summary>Phase 43D4A: reads what is open about a date, also while synchronization is off. Changes nothing.</summary>
public interface IPlacementSyncDateIssues
{
    /// <exception cref="IOException">What is recorded can't be read now.</exception>
    Task<PlacementSyncDateIssues> LoadAsync(DateOnly date, CancellationToken cancellationToken = default);
}

/// <summary>
/// Phase 43D4A (approved design 43C §9.2 and owner decision 5, 2026-12-20): which open conflicts affect one date's placement. The roster
/// never does. Pure. Where it can't be told from the values whether the date is affected, it counts.
/// </summary>
public static class PlacementSyncDateConflicts
{
    // A rule matters on a date only through the status it gives, whatever the park does.
    private static readonly PlacementParkDay[] Parks =
    [
        new(Calendar.OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM"),
        new(Calendar.OperationsCalendarOperatingState.Closed, null),
        PlacementParkDay.NotChecked,
    ];

    /// <param name="records">At least the setup part and the date's month.</param>
    /// <param name="saved">The date as saved here; it may be newer than the records, or changed while synchronization is off.</param>
    public static PlacementSyncDateIssues On(DateOnly date, PlacementSyncRecords records, PlacementDay saved, PlacementSyncIds ids)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(ids);
        var places = records.Places;
        var used = records.Fields
            .Where(f => PlacementSyncKeys.TryDay(f.Key, out var day, out _, out _, out _) && day == date && f.Value.Values.Any(v => v.Value.Length > 0))
            .Select(f => PlacementSyncKeys.PlaceOf(f.Key)).OfType<string>()
            .Concat(saved.Assignments.Where(a => a.IsClosed || a.Open.Length > 0 || a.Close.Length > 0).Select(a => ids.ToShared(a.LocationId)))
            .Select(places.Canonical).ToHashSet(StringComparer.Ordinal);
        return new PlacementSyncDateIssues(
            records.Conflicts().Count(c => Affects(c, date, used)),
            records.SameNamedPlaces().Count(p => used.Contains(p.One) && used.Contains(p.Other)));
    }

    private static bool Affects(PlacementSyncConflict conflict, DateOnly date, HashSet<string> used)
    {
        var key = conflict.Candidates[0].Key; // of a combined location: the one name all its originals have
        var values = conflict.Candidates.Select(c => c.Value);
        return key.Split('/')[0] switch
        {
            "person" => false,
            "day" => !PlacementSyncKeys.TryDay(key, out var day, out _, out _, out _) || day == date,
            "choice" => key.EndsWith("/" + PlacementSyncKeys.Format(date), StringComparison.Ordinal),
            "range" => values.Any(v => v.Length > 0 && (!PlacementSyncText.TryRange(v, out var range) || range.Covers(date))),
            "rule" => values.Select(v => Effect(v, date)).Distinct(StringComparer.Ordinal).Count() > 1,
            "place" => used.Contains(PlacementSyncKeys.PlaceOf(key)!),
            _ => true,
        };
    }

    private static string Effect(string text, DateOnly date) => PlacementSyncText.TryRule(text, out var versions)
        ? string.Join(' ', Parks.Select(p => PlacementLocationRuleEvaluator.EvaluateRule(new PlacementLocationSettings(string.Empty, null, versions).RuleOn(date), date, p).Status))
        : text;
}
