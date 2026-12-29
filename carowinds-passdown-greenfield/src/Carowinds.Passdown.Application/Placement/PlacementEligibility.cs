namespace Carowinds.Passdown.Application.Placement;

/// <summary>Why one name in a placement field can't go there, or is worth a note.</summary>
public enum PlacementNameIssue
{
    /// <summary>Admissions One: a Team Lead.</summary>
    TeamLead,

    /// <summary>Admissions One: not on the roster at all.</summary>
    NotOnRoster,

    /// <summary>On the roster but inactive (Admissions One: not allowed; elsewhere: a quiet note).</summary>
    Inactive,

    /// <summary>Admissions One: the roster has no active Supervisor &amp; Above yet.</summary>
    NoSupervisors,

    /// <summary>Phase 43D4A: Admissions One: synchronization received contradictory details about this name, and nobody has decided yet.</summary>
    Unsettled,
}

public sealed record PlacementNameProblem(string Name, PlacementNameIssue Issue);

/// <summary>The result of checking one field's text: names that are not allowed, and names worth a quiet note.</summary>
public sealed record PlacementNameCheck(IReadOnlyList<PlacementNameProblem> NotAllowed, IReadOnlyList<string> InactiveNotes)
{
    public static PlacementNameCheck Fine { get; } = new([], []);

    public bool IsAllowed => NotAllowed.Count == 0;

    /// <summary>"Admissions One needs Supervisor &amp; Above: Synthetic Kim (Team Lead)." or null.</summary>
    public string? Message
    {
        get
        {
            if (NotAllowed.Count == 0)
            {
                return null;
            }

            var unsettled = NotAllowed.Where(p => p.Issue == PlacementNameIssue.Unsettled).Select(p => p.Name).Distinct().ToArray();
            var others = NotAllowed.Where(p => p.Issue != PlacementNameIssue.Unsettled).ToArray();
            var parts = new List<string>();
            if (unsettled.Length > 0)
            {
                parts.Add($"{(unsettled.Length == 1 ? unsettled[0] + "'s eligibility" : "The eligibility of " + string.Join(", ", unsettled))} for Admissions One is unresolved. Review the roster conflict before assigning them.");
            }

            if (others.Length > 0)
            {
                parts.Add(others[0].Issue == PlacementNameIssue.NoSupervisors
                    ? "Admissions One needs Supervisor & Above, and the roster has none yet. Add them in Settings → Admissions Roster."
                    : "Admissions One needs Supervisor & Above: " + string.Join(", ", others.Select(p => $"{p.Name} ({Describe(p.Issue)})")) + ".");
            }

            return string.Join(" ", parts);
        }
    }

    /// <summary>"Inactive on the roster: Synthetic Kim" or null.</summary>
    public string? Note => InactiveNotes.Count == 0 ? null : "Inactive on the roster: " + string.Join(", ", InactiveNotes);

    private static string Describe(PlacementNameIssue issue) => issue switch
    {
        PlacementNameIssue.TeamLead => "Team Lead",
        PlacementNameIssue.Inactive => "inactive",
        _ => "not on the roster",
    };
}

/// <summary>
/// Phase 40D (owner decisions R3–R6, 2026-12-11): the one place that decides who may be placed where. Admissions One
/// (stable id <see cref="AdmissionsOneId"/>) needs every name in the field to be an active Supervisor &amp; Above member;
/// every other location and Breaker / Float take any text, with a quiet note for a known inactive member. A field holds
/// several people as "A/B" or "A, B", exactly as placements always have. Pure; no I/O.
/// Phase 43D4A (owner decision 4, 2026-12-20): a name whose eligibility synchronization left open is refused at Admissions One everywhere
/// until someone decides (<see cref="AdmissionsRoster.IsUnsettled"/>).
/// </summary>
public static class PlacementEligibility
{
    public const string AdmissionsOneId = "admissions-one";

    /// <summary>The people in a field: split on "/" and ",", trimmed; blanks and the word "Closed" are not names.</summary>
    public static IReadOnlyList<string> Names(string? text) =>
        (text ?? string.Empty).Split(['/', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(n => n.Length > 0 && !n.Equals("Closed", StringComparison.OrdinalIgnoreCase))
            .ToArray();

    public static bool IsRestricted(string? locationId) => locationId == AdmissionsOneId;

    /// <summary>Checks a field at <paramref name="locationId"/> (null = Breaker / Float).</summary>
    public static PlacementNameCheck Check(string? locationId, string? text, AdmissionsRoster roster)
    {
        ArgumentNullException.ThrowIfNull(roster);
        var names = Names(text);
        if (names.Count == 0)
        {
            return PlacementNameCheck.Fine;
        }

        if (!IsRestricted(locationId))
        {
            var inactive = names.Select(roster.Find).Where(m => m is { IsActive: false }).Select(m => m!.DisplayName).Distinct().ToArray();
            return inactive.Length == 0 ? PlacementNameCheck.Fine : new PlacementNameCheck([], inactive);
        }

        if (!roster.HasActiveSupervisor && !names.Any(roster.IsUnsettled))
        {
            return new PlacementNameCheck([new PlacementNameProblem(names[0], PlacementNameIssue.NoSupervisors)], []);
        }

        var problems = new List<PlacementNameProblem>();
        foreach (var name in names)
        {
            var member = roster.Find(name);
            var issue = roster.IsUnsettled(name) ? PlacementNameIssue.Unsettled : member switch
            {
                null => PlacementNameIssue.NotOnRoster,
                { IsActive: false } => PlacementNameIssue.Inactive,
                { IsSupervisor: false } => PlacementNameIssue.TeamLead,
                _ => (PlacementNameIssue?)null,
            };
            if (issue is { } found)
            {
                problems.Add(new PlacementNameProblem(member?.DisplayName ?? name, found));
            }
        }

        return problems.Count == 0 ? PlacementNameCheck.Fine : new PlacementNameCheck(problems, []);
    }

    /// <summary>
    /// For copies: the field's text keeping only names allowed at <paramref name="locationId"/> (inactive members are
    /// never copied anywhere), and the names left out with why.
    /// </summary>
    public static (string Text, IReadOnlyList<PlacementNameProblem> Removed) Filter(string? locationId, string? text, AdmissionsRoster roster)
    {
        ArgumentNullException.ThrowIfNull(roster);
        var names = Names(text);
        if (names.Count == 0)
        {
            return (text?.Trim() ?? string.Empty, []);
        }

        var kept = new List<string>();
        var removed = new List<PlacementNameProblem>();
        var check = Check(locationId, text, roster);
        foreach (var name in names)
        {
            var member = roster.Find(name);
            if (member is { IsActive: false })
            {
                removed.Add(new PlacementNameProblem(member.DisplayName, PlacementNameIssue.Inactive));
            }
            else if (check.NotAllowed.FirstOrDefault(p => p.Issue == PlacementNameIssue.NoSupervisors) is not null)
            {
                removed.Add(new PlacementNameProblem(name, PlacementNameIssue.NoSupervisors));
            }
            else if (check.NotAllowed.FirstOrDefault(p => AdmissionsRoster.Normalize(p.Name) == AdmissionsRoster.Normalize(name)) is { } problem)
            {
                removed.Add(problem);
            }
            else
            {
                kept.Add(name);
            }
        }

        return removed.Count == 0 ? (text!.Trim(), []) : (string.Join("/", kept), removed);
    }

    /// <summary>Phase 43D4A: a date without the names Admissions One doesn't allow; everything else as given. The names left out, with why.</summary>
    public static (PlacementDay Day, IReadOnlyList<PlacementNameProblem> Removed) WithoutRefused(PlacementDay day, AdmissionsRoster roster)
    {
        ArgumentNullException.ThrowIfNull(day);
        var removed = new List<PlacementNameProblem>();
        var assignments = day.Assignments.Select(a =>
        {
            if (!IsRestricted(a.LocationId))
            {
                return a;
            }

            var (open, close) = (Filter(a.LocationId, a.Open, roster), Filter(a.LocationId, a.Close, roster));
            removed.AddRange(open.Removed.Concat(close.Removed));
            return a with { Open = open.Text, Close = close.Text };
        }).ToArray();
        return removed.Count == 0 ? (day, removed) : (new PlacementDay(assignments, day.Breakers), removed);
    }

    /// <summary>
    /// Suggestions for a field, best first: for Admissions One the active Supervisor &amp; Above members; elsewhere every
    /// active member, then names used before that are not inactive roster members (no repeats, case and spaces ignored).
    /// </summary>
    public static IReadOnlyList<string> Suggestions(bool restricted, AdmissionsRoster roster, IEnumerable<string> knownNames)
    {
        ArgumentNullException.ThrowIfNull(roster);
        var active = roster.Members.Where(m => m.IsActive && (!restricted || (m.IsSupervisor && !roster.IsUnsettled(m.DisplayName)))).Select(m => m.DisplayName);
        if (restricted)
        {
            return active.ToArray();
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var name in active.Concat(knownNames ?? []))
        {
            var key = AdmissionsRoster.Normalize(name);
            if (key.Length > 0 && roster.Find(name) is not { IsActive: false } && seen.Add(key))
            {
                list.Add(name);
            }
        }

        return list;
    }
}
