namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>
/// Phase 43D4A (owner decision 4, 2026-12-20): whose eligibility for Admissions One is open. The same received values give the same answer
/// on every computer. It decides nothing: no role, status or identity is preferred, and only new assignments are concerned. Pure.
/// </summary>
public static class PlacementSyncEligibility
{
    private const string Supervisor = nameof(AdmissionsRosterGroup.SupervisorAndAbove);

    /// <summary>
    /// The names (in their comparison form) for which some of the open choices allow Admissions One and some don't. For a detail nobody
    /// contradicts, the saved roster counts. Two people with one name are both looked at, because the name is all an assignment has.
    /// </summary>
    public static IReadOnlySet<string> Unsettled(IReadOnlyDictionary<string, PlacementSyncField> fields, AdmissionsRoster roster)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(roster);
        var people = fields.Keys.Where(k => k.StartsWith("person/", StringComparison.Ordinal)).Select(k => k.Split('/')[1]).ToHashSet(StringComparer.Ordinal);
        if (!people.Any(id => new[] { "name", "role", "active" }.Any(d => IsOpen(id, d)) || roster.FindById(id) is null))
        {
            return new HashSet<string>(); // nothing contradicts, and nobody waits beside the roster
        }

        var found = new Dictionary<string, (bool May, bool MayNot)>(StringComparer.Ordinal);
        foreach (var member in roster.Members.Where(m => !people.Contains(m.Id)))
        {
            Add(member.DisplayName, member is { IsActive: true, IsSupervisor: true }, member is not { IsActive: true, IsSupervisor: true });
        }

        foreach (var id in people)
        {
            var member = roster.FindById(id);
            var roles = Values(id, "role", member?.Group.ToString());
            var states = Values(id, "active", member is null ? null : member.IsActive ? PlacementSyncKeys.Active : PlacementSyncKeys.Inactive);
            foreach (var name in Values(id, "name", member?.DisplayName))
            {
                Add(name, roles.Contains(Supervisor) && states.Contains(PlacementSyncKeys.Active), roles.Any(r => r != Supervisor) || states.Any(s => s != PlacementSyncKeys.Active));
            }
        }

        return found.Where(f => f.Value is (true, true)).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);

        bool IsOpen(string id, string detail) => fields.GetValueOrDefault(PlacementSyncKeys.Person(id, detail)) is { IsConflict: true };

        HashSet<string> Values(string id, string detail, string? saved)
        {
            var known = (fields.GetValueOrDefault(PlacementSyncKeys.Person(id, detail))?.Values ?? []).Select(v => v.Value);
            return new HashSet<string>(saved is null ? known : IsOpen(id, detail) ? known.Append(saved) : [saved], StringComparer.Ordinal);
        }

        void Add(string name, bool may, bool mayNot)
        {
            var key = AdmissionsRoster.Normalize(name);
            var now = found.GetValueOrDefault(key);
            found[key] = (now.May || may, now.MayNot || mayNot);
        }
    }

    /// <summary>
    /// Whether the user may choose this value for a field. The one this computer already has, a clear, and another computer's entry for a
    /// date before <paramref name="today"/> are what is recorded, not a new assignment; anything else at Admissions One follows the roster.
    /// </summary>
    public static bool MayChoose(PlacementSyncConflict conflict, PlacementSyncDecision decision, AdmissionsRoster roster, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        ArgumentNullException.ThrowIfNull(decision);
        return conflict.Kind != PlacementSyncConflictKind.Values
            || decision.Kind != PlacementSyncDecisionKind.Use
            || !PlacementSyncKeys.TryDay(conflict.Candidates[0].Key, out var date, out var place, out var kind, out _)
            || kind is not (PlacementFieldKind.Open or PlacementFieldKind.Close)
            || conflict.Candidates.Any(c => c.Value == decision.Value && (c.IsHere || date < today))
            || PlacementEligibility.Check(place, decision.Value, roster).IsAllowed;
    }
}
