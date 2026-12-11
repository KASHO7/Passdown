namespace Carowinds.Passdown.Application.Placement;

/// <summary>A location whose names were not copied to a date, and why (spec §24A.13, Phase 40C).</summary>
public sealed record PlacementCopySkip(string LocationId, string Reason);

/// <summary>What a copy would write to one destination date.</summary>
public sealed record PlacementCopyPlan(DateOnly Date, PlacementDay Day, IReadOnlyList<PlacementCopySkip> Skipped, bool ParkClosed)
{
    /// <summary>Nothing to write: the park is closed that date, or every name went to a closed location.</summary>
    public bool IsEmpty => ParkClosed || Day.IsEmpty;
}

/// <summary>
/// Phase 40C (spec §24A.13, D7): decides what a copy writes to a destination date, using that date's park operation and
/// location rules. Pure; no I/O. Names are copied only to locations that are not closed on the destination (a location
/// whose status is unknown or manual is copied); nothing is copied to a date the park is confirmed closed (a private
/// buyout, manual-hours or unknown-hours date is eligible); per-date Closed choices are never copied. Breaker / Float
/// names are copied whenever the date is eligible. Never adds names that were not in the source.
/// </summary>
public static class PlacementCopyPlanner
{
    public static PlacementCopyPlan Plan(PlacementDay source, DateOnly destination, PlacementParkDay park, PlacementRuleSet rules)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(park);
        ArgumentNullException.ThrowIfNull(rules);

        if (park.IsClosed)
        {
            return new PlacementCopyPlan(destination, PlacementDay.Empty, [], ParkClosed: true);
        }

        var kept = new List<PlacementAssignment>();
        var skipped = new List<PlacementCopySkip>();
        foreach (var assignment in source.Assignments.Where(a => a.HasNames))
        {
            var state = PlacementLocationRuleEvaluator.Evaluate(assignment.LocationId, destination, park, rules);
            if (state.IsClosed)
            {
                skipped.Add(new PlacementCopySkip(assignment.LocationId, state.Reason));
            }
            else
            {
                kept.Add(assignment with { IsClosed = false });
            }
        }

        return new PlacementCopyPlan(destination, new PlacementDay(kept, source.Breakers), skipped, ParkClosed: false);
    }
}
