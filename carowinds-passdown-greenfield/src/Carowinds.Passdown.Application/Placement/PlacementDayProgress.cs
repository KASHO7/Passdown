namespace Carowinds.Passdown.Application.Placement;

/// <summary>
/// RC.19 Stage 4 (spec §8): how far one date's placement is, for the Dashboard. Uses the names and location rules as Placement does and
/// changes neither. A location without an automatic status and without names isn't counted: nothing says it should be open.
/// </summary>
/// <param name="Open">Locations open that date: by their rule or an exception, or because someone is placed there.</param>
/// <param name="Missing">Names of open locations without anyone.</param>
/// <param name="OneNameOnly">Open locations with only an opening or only a closing name, where both are usual. A hint, not a fault.</param>
/// <param name="IsStarted">Something is saved for the date.</param>
public sealed record PlacementDayProgress(int Open, IReadOnlyList<string> Missing, IReadOnlyList<string> OneNameOnly, bool IsStarted, bool IsParkClosed)
{
    /// <summary>One name is a complete placement here (owner, 2026-12-30).</summary>
    private static readonly string[] OneNameIsEnough = ["lost-and-found", "south-gate"];

    public int Filled => Open - Missing.Count;

    /// <summary>Names are still to be entered. One name only never counts as open work.</summary>
    public bool HasOpenWork => Missing.Count > 0 || (!IsStarted && !IsParkClosed);

    public static PlacementDayProgress For(DateOnly date, PlacementParkDay park, IReadOnlyList<PlacementLocation> locations, PlacementDay day, PlacementRuleSet rules)
    {
        ArgumentNullException.ThrowIfNull(park);
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(day);
        ArgumentNullException.ThrowIfNull(rules);

        var open = 0;
        var missing = new List<string>();
        var single = new List<string>();
        foreach (var location in locations.Where(l => !l.IsHidden || day.For(l.Id) is { IsEmpty: false }))
        {
            var assignment = day.For(location.Id);
            var hasOpen = PlacementEligibility.Names(assignment?.Open).Count > 0;
            var hasClose = PlacementEligibility.Names(assignment?.Close).Count > 0;
            var hasPeople = hasOpen || hasClose;
            var state = PlacementLocationRuleEvaluator.Evaluate(location.Id, date, park, rules, assignment?.IsClosed ?? false);

            // "Closed" typed into a field is a status, not a person. Names on a location that a rule closes are Placement's to show.
            if (state.IsClosed || (!hasPeople && (assignment?.HasNames == true || state.Status != PlacementLocationStatus.Operating)))
            {
                continue;
            }

            open++;
            if (!hasPeople)
            {
                missing.Add(location.Name);
            }
            else if (hasOpen != hasClose && string.IsNullOrWhiteSpace(hasOpen ? assignment!.Close : assignment!.Open) && !OneNameIsEnough.Contains(location.Id))
            {
                single.Add(location.Name);
            }
        }

        return new PlacementDayProgress(open, missing, single, !day.IsEmpty, park.IsClosed);
    }
}
