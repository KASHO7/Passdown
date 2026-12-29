namespace Carowinds.Passdown.Application.Placement;

/// <summary>Phase 43D1: the kinds of value one date's placement holds.</summary>
public enum PlacementFieldKind
{
    Open,
    Close,

    /// <summary>The date's own Closed choice for a location.</summary>
    Closed,
    Breaker,
}

/// <summary>Phase 43D1: one separately saved value on a date — a location's Open, Close or Closed, or a Breaker / Float slot.</summary>
public readonly record struct PlacementField(PlacementFieldKind Kind, string LocationId, int Slot)
{
    public static PlacementField Open(string locationId) => new(PlacementFieldKind.Open, locationId, 0);

    public static PlacementField Close(string locationId) => new(PlacementFieldKind.Close, locationId, 0);

    public static PlacementField Closed(string locationId) => new(PlacementFieldKind.Closed, locationId, 0);

    public static PlacementField Breaker(int slot) => new(PlacementFieldKind.Breaker, string.Empty, slot);
}

/// <summary>
/// Phase 43D1: an intended change to one field. <paramref name="Expected"/> is the value the editor started from and
/// <paramref name="Value"/> the one it wants. Empty text is an intentional clear; a field that isn't meant to change is
/// simply not in the edit. The Closed choice is <see cref="PlacementDay.ClosedValue"/> or empty.
/// </summary>
public sealed record PlacementFieldEdit(PlacementField Field, string Expected, string Value);

/// <summary>Phase 43D1: a field whose saved value is neither the one the editor started from nor the one it wants.</summary>
public sealed record PlacementFieldConflict(PlacementField Field, string Expected, string Attempted, string Saved);

public enum PlacementEditStatus
{
    /// <summary>Every change in the edit was made.</summary>
    Applied,

    /// <summary>Nothing needed writing: the saved values are already the intended ones.</summary>
    AlreadyApplied,

    /// <summary>At least one field had changed since the editor read it. Those fields were left as saved.</summary>
    Conflict,

    /// <summary>Phase 43D4A: at least one name isn't allowed there by the roster as saved at that moment. Those fields were left as saved.</summary>
    Refused,
}

/// <summary>Phase 43D4A: an entry the store didn't save, and why.</summary>
public sealed record PlacementFieldRefusal(PlacementField Field, string Attempted, PlacementNameCheck Check);

/// <summary>Phase 43D4A: a name a save of whole dates left out, because it isn't allowed there.</summary>
public sealed record PlacementNameLeftOut(DateOnly Date, PlacementNameProblem Problem);

/// <summary>What saving whole dates did: the dates written (the others had a placement or got none), and names left out of them.</summary>
public sealed record PlacementDaysSaved(IReadOnlyList<DateOnly> Dates, IReadOnlyList<PlacementNameLeftOut> LeftOut);

/// <summary>
/// Phase 43D1: what an edit did. <paramref name="Day"/> is the date as saved afterwards. <paramref name="Changed"/> is true
/// when something was written (with <see cref="PlacementEditStatus.Conflict"/>: the edit's other, independent fields).
/// A storage failure is an exception, never a result.
/// </summary>
public sealed record PlacementEditResult(PlacementEditStatus Status, PlacementDay Day, bool Changed, IReadOnlyList<PlacementFieldConflict> Conflicts)
{
    public IReadOnlyList<PlacementFieldRefusal> Refused { get; init; } = [];
}

/// <summary>
/// Phase 43D1 (approved Phase 43C design, hazard H1): the fields one editor means to change on one date — never the whole
/// date. The store applies it to the latest saved date inside one read-change-write step, so a screen holding an older copy
/// cannot undo anything it didn't change. No clock is involved: each field says which value it replaces.
/// </summary>
/// <param name="Date">The date.</param>
/// <param name="Fields">At most one entry per field.</param>
/// <param name="IsAllOrNothing">One action over several fields (Copy from previous date): one conflict means none of it is saved.</param>
public sealed record PlacementDayEdit(DateOnly Date, IReadOnlyList<PlacementFieldEdit> Fields, bool IsAllOrNothing = false)
{
    public bool IsEmpty => Fields.Count == 0;

    /// <summary>The fields that differ between the date as the editor read it and as it should become.</summary>
    public static PlacementDayEdit Between(DateOnly date, PlacementDay before, PlacementDay after, bool isAllOrNothing = false)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var edits = new List<PlacementFieldEdit>();
        foreach (var field in PlacementDay.FieldsOf(before, after))
        {
            var (expected, value) = (before.Value(field), after.Value(field));
            if (expected != value)
            {
                edits.Add(new PlacementFieldEdit(field, expected, value));
            }
        }

        return new PlacementDayEdit(date, edits, isAllOrNothing);
    }

    /// <summary>Whether this would put a name at a location not everyone may work, so the roster has to be asked.</summary>
    public bool NeedsRoster(PlacementDay saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return Fields.Any(f => IsRestricted(f) && saved.Value(f.Field) != f.Value);
    }

    private static bool IsRestricted(PlacementFieldEdit edit) =>
        edit.Field.Kind is PlacementFieldKind.Open or PlacementFieldKind.Close && PlacementEligibility.IsRestricted(edit.Field.LocationId) && PlacementEligibility.Names(edit.Value).Count > 0;

    /// <summary>
    /// Applies the edit to the date as it is saved now. Pure: the store decides when and writes the outcome. With the
    /// <paramref name="roster"/> as saved now (Phase 43D4A) a new Admissions One entry it doesn't allow is refused; a clear never is.
    /// </summary>
    public PlacementEditResult ApplyTo(PlacementDay saved, AdmissionsRoster? roster = null)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var refused = new List<PlacementFieldRefusal>();
        var changes = new List<PlacementFieldEdit>();
        var conflicts = new List<PlacementFieldConflict>();
        foreach (var edit in Fields)
        {
            var current = saved.Value(edit.Field);
            if (current == edit.Value)
            {
                continue; // already there: a repeated save, or the same change made elsewhere
            }

            if (current == edit.Expected)
            {
                if (roster is not null && IsRestricted(edit) && PlacementEligibility.Check(edit.Field.LocationId, edit.Value, roster) is { IsAllowed: false } check)
                {
                    refused.Add(new PlacementFieldRefusal(edit.Field, edit.Value, check));
                }
                else
                {
                    changes.Add(edit);
                }
            }
            else
            {
                conflicts.Add(new PlacementFieldConflict(edit.Field, edit.Expected, edit.Value, current));
            }
        }

        if (conflicts.Count + refused.Count > 0 && IsAllOrNothing)
        {
            changes.Clear();
        }

        var status = conflicts.Count > 0 ? PlacementEditStatus.Conflict : refused.Count > 0 ? PlacementEditStatus.Refused : changes.Count > 0 ? PlacementEditStatus.Applied : PlacementEditStatus.AlreadyApplied;
        return new PlacementEditResult(status, saved.With(changes.Select(c => (c.Field, c.Value))), changes.Count > 0, conflicts) { Refused = refused };
    }
}
