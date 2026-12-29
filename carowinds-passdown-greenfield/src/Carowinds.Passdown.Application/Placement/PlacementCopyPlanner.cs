namespace Carowinds.Passdown.Application.Placement;

/// <summary>A location whose names were not copied to a date, and why (spec §24A.13, Phase 40C).</summary>
/// <remarks>Phase 40D: <paramref name="IsEligibility"/> marks a name left out because of who may be placed there (R3–R6).</remarks>
public sealed record PlacementCopySkip(string LocationId, string Reason, bool IsEligibility = false);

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
/// Phase 40D (R3–R6): with a roster, Admissions One keeps only active Supervisor &amp; Above names and inactive roster
/// members are copied nowhere (Breaker / Float included), so a copy can't place anyone a person could not type there.
/// </summary>
public static class PlacementCopyPlanner
{
    public static PlacementCopyPlan Plan(PlacementDay source, DateOnly destination, PlacementParkDay park, PlacementRuleSet rules, AdmissionsRoster? roster = null)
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
            else if (roster is null)
            {
                kept.Add(assignment with { IsClosed = false });
            }
            else
            {
                var (open, openRemoved) = PlacementEligibility.Filter(assignment.LocationId, assignment.Open, roster);
                var (close, closeRemoved) = PlacementEligibility.Filter(assignment.LocationId, assignment.Close, roster);
                skipped.AddRange(openRemoved.Concat(closeRemoved).Select(p => new PlacementCopySkip(assignment.LocationId, Reason(p), IsEligibility: true)));
                if (open.Length > 0 || close.Length > 0)
                {
                    kept.Add(new PlacementAssignment(assignment.LocationId, open, close, false));
                }
            }
        }

        var breakers = source.Breakers.ToArray();
        if (roster is not null)
        {
            for (var i = 0; i < breakers.Length; i++)
            {
                var (text, removed) = PlacementEligibility.Filter(null, breakers[i], roster);
                breakers[i] = text;
                var label = i < PlacementDay.BreakerSlotLabels.Count ? PlacementDay.BreakerSlotLabels[i] : (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                skipped.AddRange(removed.Select(p => new PlacementCopySkip("Breaker / Float " + label, Reason(p), IsEligibility: true)));
            }
        }

        return new PlacementCopyPlan(destination, new PlacementDay(kept, breakers), skipped, ParkClosed: false);
    }

    /// <summary>"Synthetic Kim is a Team Lead" — the reason a name was not copied or imported.</summary>
    public static string Reason(PlacementNameProblem problem) => problem.Issue switch
    {
        PlacementNameIssue.TeamLead => $"{problem.Name} is a Team Lead",
        PlacementNameIssue.Inactive => $"{problem.Name} is inactive on the roster",
        PlacementNameIssue.NoSupervisors => "no Supervisor & Above on the roster yet",
        PlacementNameIssue.Unsettled => $"{problem.Name}'s eligibility is unresolved",
        _ => $"{problem.Name} is not Supervisor & Above",
    };
}
