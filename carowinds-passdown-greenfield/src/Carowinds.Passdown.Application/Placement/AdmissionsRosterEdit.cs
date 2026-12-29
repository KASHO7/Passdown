namespace Carowinds.Passdown.Application.Placement;

/// <summary>Phase 43D2A: one person as the screen had them (null when being added) and as they should become. Only what differs is meant to change.</summary>
public sealed record AdmissionsRosterChange(AdmissionsRosterMember? Before, AdmissionsRosterMember After);

public enum AdmissionsRosterConflictKind
{
    /// <summary>The same detail was changed to something else meanwhile.</summary>
    Changed,

    /// <summary>Someone with that name was added or renamed meanwhile.</summary>
    NameTaken,

    /// <summary>The person is not in the saved roster.</summary>
    Missing,
}

/// <summary>Phase 43D2A: why a change was not made. <paramref name="Saved"/> is the saved person it ran into (null when missing).</summary>
public sealed record AdmissionsRosterConflict(AdmissionsRosterConflictKind Kind, AdmissionsRosterChange Change, AdmissionsRosterMember? Saved);

/// <summary>Phase 43D2A: the roster as saved afterwards. With conflicts nothing was changed.</summary>
public sealed record AdmissionsRosterEditResult(AdmissionsRoster Roster, bool Changed, IReadOnlyList<AdmissionsRosterConflict> Conflicts);

/// <summary>
/// Phase 43D2A (approved Phase 43C design, hazard H2): one action on the roster — never the whole roster. The store applies it
/// to the roster as saved at that moment, so a screen with an older copy can't undo anyone else's change. One action is all or
/// nothing (Add several adds everyone or no one). People are matched by id only, never by a similar name.
/// </summary>
public sealed record AdmissionsRosterEdit(IReadOnlyList<AdmissionsRosterChange> Changes)
{
    /// <summary>What <paramref name="after"/> changes in or adds to <paramref name="before"/>. (People are deactivated, never removed.)</summary>
    public static AdmissionsRosterEdit Between(AdmissionsRoster before, AdmissionsRoster after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return new AdmissionsRosterEdit([.. after.Members
            .Select(m => new AdmissionsRosterChange(before.FindById(m.Id), m))
            .Where(c => c.Before != c.After)]);
    }

    /// <summary>Applies the action to the saved roster. Pure: the store writes the outcome.</summary>
    public AdmissionsRosterEditResult ApplyTo(AdmissionsRoster saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var members = saved.Members.ToList();
        var conflicts = new List<AdmissionsRosterConflict>();
        foreach (var change in Changes)
        {
            var index = members.FindIndex(m => m.Id == change.After.Id);
            var current = index < 0 ? null : members[index];
            var updated = change.After;
            if (change.Before is { } before)
            {
                if (current is null)
                {
                    conflicts.Add(new AdmissionsRosterConflict(AdmissionsRosterConflictKind.Missing, change, null));
                    continue;
                }

                if (Differs(before.DisplayName, change.After.DisplayName, current.DisplayName)
                    || Differs(before.Group, change.After.Group, current.Group)
                    || Differs(before.IsActive, change.After.IsActive, current.IsActive))
                {
                    conflicts.Add(new AdmissionsRosterConflict(AdmissionsRosterConflictKind.Changed, change, current));
                    continue;
                }

                updated = new AdmissionsRosterMember(
                    current.Id,
                    before.DisplayName == change.After.DisplayName ? current.DisplayName : change.After.DisplayName,
                    before.Group == change.After.Group ? current.Group : change.After.Group,
                    before.IsActive == change.After.IsActive ? current.IsActive : change.After.IsActive);
            }
            else if (current is not null)
            {
                continue; // this very addition is already saved
            }

            var key = AdmissionsRoster.Normalize(updated.DisplayName);
            if (current?.DisplayName != updated.DisplayName
                && members.FirstOrDefault(m => m.Id != updated.Id && AdmissionsRoster.Normalize(m.DisplayName) == key) is { } other)
            {
                conflicts.Add(new AdmissionsRosterConflict(AdmissionsRosterConflictKind.NameTaken, change, other));
                continue;
            }

            if (index < 0)
            {
                members.Add(updated);
            }
            else
            {
                members[index] = updated;
            }
        }

        if (conflicts.Count > 0)
        {
            return new AdmissionsRosterEditResult(saved, false, conflicts);
        }

        var changed = members.Count != saved.Members.Count || members.Any(m => saved.FindById(m.Id) != m);
        return new AdmissionsRosterEditResult(changed ? saved.With(members) : saved, changed, []);

        // Meant to change, and the saved value is neither the one it started from nor the one it wants.
        static bool Differs<T>(T before, T after, T current) =>
            !EqualityComparer<T>.Default.Equals(before, after)
            && !EqualityComparer<T>.Default.Equals(current, before)
            && !EqualityComparer<T>.Default.Equals(current, after);
    }
}
