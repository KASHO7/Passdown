namespace Carowinds.Passdown.Application.Placement;

/// <summary>Where one roster member is placed on a date: a location's shift, or a Breaker / Float slot.</summary>
public sealed record PlacementRosterSpot(string Place, string Shift)
{
    /// <summary>"Admissions One · Open" or "Breaker / Float · PM 1".</summary>
    public override string ToString() => $"{Place} · {Shift}";
}

/// <summary>One active roster member and where they are placed on the date (none = unassigned).</summary>
public sealed record PlacementRosterMemberStatus(AdmissionsRosterMember Member, IReadOnlyList<PlacementRosterSpot> Spots)
{
    public bool IsPlaced => Spots.Count > 0;

    /// <summary>In two locations on the same shift (Breaker / Float not counted).</summary>
    public bool IsPlacedTwice => Spots.Where(s => s.Place != PlacementRosterStatus.BreakerPlace)
        .GroupBy(s => s.Shift).Any(g => g.Count() > 1);
}

/// <summary>The roster panel's content for one date: active members by group, with where each one is placed.</summary>
public sealed record PlacementRosterStatusResult(
    IReadOnlyList<PlacementRosterMemberStatus> Supervisors,
    IReadOnlyList<PlacementRosterMemberStatus> TeamLeads)
{
    public int ActiveCount => Supervisors.Count + TeamLeads.Count;

    public int PlacedCount => Supervisors.Count(m => m.IsPlaced) + TeamLeads.Count(m => m.IsPlaced);

    /// <summary>"9 of 14 roster members placed" (or "No active roster members").</summary>
    public string Summary => ActiveCount == 0
        ? "No active roster members"
        : $"{PlacedCount} of {ActiveCount} roster {(ActiveCount == 1 ? "member" : "members")} placed";
}

/// <summary>
/// Phase 40D (owner decision R9): who on the roster is placed on one date, and where — read from the date's placements by
/// display name (R2), the same way names are matched everywhere else. Inactive members are left out. Names that are not
/// on the roster are not listed. Pure; no I/O; never changes the roster or the placements.
/// </summary>
public static class PlacementRosterStatus
{
    public const string BreakerPlace = "Breaker / Float";

    public static PlacementRosterStatusResult For(
        AdmissionsRoster roster, PlacementDay day, Func<string, string> locationName)
    {
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(day);
        ArgumentNullException.ThrowIfNull(locationName);

        var spots = new Dictionary<string, List<PlacementRosterSpot>>(StringComparer.Ordinal);
        void Add(string? text, string place, string shift)
        {
            foreach (var name in PlacementEligibility.Names(text))
            {
                if (roster.Find(name) is { IsActive: true } member)
                {
                    if (!spots.TryGetValue(member.Id, out var list))
                    {
                        spots[member.Id] = list = [];
                    }

                    list.Add(new PlacementRosterSpot(place, shift));
                }
            }
        }

        foreach (var assignment in day.Assignments.Where(a => !a.IsClosed))
        {
            var place = locationName(assignment.LocationId);
            Add(assignment.Open, place, "Open");
            Add(assignment.Close, place, "Close");
        }

        for (var i = 0; i < day.Breakers.Count; i++)
        {
            Add(day.Breakers[i], BreakerPlace, i < PlacementDay.BreakerSlotLabels.Count ? PlacementDay.BreakerSlotLabels[i] : $"{i + 1}");
        }

        IReadOnlyList<PlacementRosterMemberStatus> Group(bool supervisors) => roster.Members
            .Where(m => m.IsActive && m.IsSupervisor == supervisors)
            .OrderBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(m => new PlacementRosterMemberStatus(m, spots.TryGetValue(m.Id, out var list) ? list : []))
            .ToArray();

        return new PlacementRosterStatusResult(Group(supervisors: true), Group(supervisors: false));
    }
}
