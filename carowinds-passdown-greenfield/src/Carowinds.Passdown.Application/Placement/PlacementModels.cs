namespace Carowinds.Passdown.Application.Placement;

/// <summary>
/// Phase 40 (spec §24A.4): one Admissions placement location. <see cref="Id"/> is stable for the life of the location
/// (renaming keeps it), so saved placements keep pointing at the right row. Hidden locations keep their history.
/// </summary>
public sealed record PlacementLocation(string Id, string Name, bool IsHidden = false);

/// <summary>Phase 40 (spec §24A.3): one location's names for one date. Closed means the location is closed that day.</summary>
public sealed record PlacementAssignment(string LocationId, string Open, string Close, bool IsClosed)
{
    public bool HasNames => !string.IsNullOrWhiteSpace(Open) || !string.IsNullOrWhiteSpace(Close);

    public bool IsEmpty => !IsClosed && !HasNames;
}

/// <summary>
/// Phase 40 (spec §24A.3): one date's Admissions placement. <see cref="Breakers"/> always holds exactly four slots, in the
/// order AM 1, AM 2, PM 1, PM 2.
/// </summary>
public sealed record PlacementDay
{
    public const int BreakerSlotCount = 4;

    public static IReadOnlyList<string> BreakerSlotLabels { get; } = ["AM 1", "AM 2", "PM 1", "PM 2"];

    public static PlacementDay Empty { get; } = new([], ["", "", "", ""]);

    public PlacementDay(IReadOnlyList<PlacementAssignment> assignments, IReadOnlyList<string> breakers)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(breakers);
        Assignments = assignments.Where(a => !a.IsEmpty).ToArray();
        Breakers = Enumerable.Range(0, BreakerSlotCount)
            .Select(i => i < breakers.Count ? (breakers[i] ?? string.Empty).Trim() : string.Empty)
            .ToArray();
    }

    /// <summary>Only locations with a name or a Closed choice; empty rows are not stored.</summary>
    public IReadOnlyList<PlacementAssignment> Assignments { get; }

    public IReadOnlyList<string> Breakers { get; }

    public bool IsEmpty => Assignments.Count == 0 && Breakers.All(string.IsNullOrWhiteSpace);

    public PlacementAssignment? For(string locationId) =>
        Assignments.FirstOrDefault(a => string.Equals(a.LocationId, locationId, StringComparison.Ordinal));

    /// <summary>Phase 43D1: the text a set Closed choice has as a field value (not set is empty).</summary>
    public const string ClosedValue = "Closed";

    /// <summary>Phase 43D1: one field's value, trimmed; empty when nothing is saved for it.</summary>
    public string Value(PlacementField field) => field.Kind switch
    {
        PlacementFieldKind.Open => (For(field.LocationId)?.Open ?? string.Empty).Trim(),
        PlacementFieldKind.Close => (For(field.LocationId)?.Close ?? string.Empty).Trim(),
        PlacementFieldKind.Closed => For(field.LocationId) is { IsClosed: true } ? ClosedValue : string.Empty,
        PlacementFieldKind.Breaker => Breakers[field.Slot],
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    /// <summary>Phase 43D1: this date with only the given fields changed. Every other assignment stays as it is, in its place.</summary>
    public PlacementDay With(IEnumerable<(PlacementField Field, string Value)> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var assignments = Assignments.ToList();
        var breakers = Breakers.ToArray();
        foreach (var (field, value) in changes)
        {
            if (field.Kind == PlacementFieldKind.Breaker)
            {
                breakers[field.Slot] = value;
                continue;
            }

            var index = assignments.FindIndex(a => string.Equals(a.LocationId, field.LocationId, StringComparison.Ordinal));
            if (index < 0)
            {
                index = assignments.Count;
                assignments.Add(new PlacementAssignment(field.LocationId, string.Empty, string.Empty, false));
            }

            assignments[index] = field.Kind switch
            {
                PlacementFieldKind.Open => assignments[index] with { Open = value },
                PlacementFieldKind.Close => assignments[index] with { Close = value },
                _ => assignments[index] with { IsClosed = value.Length > 0 },
            };
        }

        return new PlacementDay(assignments, breakers);
    }

    /// <summary>Phase 43D1: every field either date has a place for, once each.</summary>
    public static IEnumerable<PlacementField> FieldsOf(PlacementDay one, PlacementDay other)
    {
        ArgumentNullException.ThrowIfNull(one);
        ArgumentNullException.ThrowIfNull(other);
        foreach (var id in one.Assignments.Concat(other.Assignments).Select(a => a.LocationId).Distinct(StringComparer.Ordinal))
        {
            yield return PlacementField.Open(id);
            yield return PlacementField.Close(id);
            yield return PlacementField.Closed(id);
        }

        for (var slot = 0; slot < BreakerSlotCount; slot++)
        {
            yield return PlacementField.Breaker(slot);
        }
    }

    /// <summary>Value equality over contents (records compare lists by reference).</summary>
    public bool SameAs(PlacementDay other) =>
        other is not null
        && Assignments.SequenceEqual(other.Assignments)
        && Breakers.SequenceEqual(other.Breakers, StringComparer.Ordinal);
}

/// <summary>Phase 40 (spec §24A.4): the default locations, taken from the Admissions placement workbook.</summary>
public static class PlacementDefaults
{
    public static IReadOnlyList<PlacementLocation> Locations { get; } =
    [
        new("admissions-one", "Admissions One"),
        new("access-control", "Access Control (1220)"),
        new("guest-services", "Guest Services (1230)"),
        new("waterpark-gate", "Waterpark Gate (1250)"),
        new("toll-plaza", "Toll Plaza (1260)"),
        new("sales", "Sales (1240)"),
        new("south-gate", "South Gate (1270)"),
        new("guest-experience", "Guest Experience (1280)"),
        new("lost-and-found", "Lost & Found (1285)"),
        new("training", "Training"),
        new("administration", "Administration / Office"),
    ];

    /// <summary>
    /// The id of a location the user adds. Phase 43D2A (approved Phase 43C design §7.5): random, so computers that each add
    /// one never choose the same id. It never depends on the name and is never used again. Locations added before keep their
    /// "custom-1" style id.
    /// </summary>
    public static string NewLocationId() => $"custom-{Guid.NewGuid():N}";
}

/// <summary>
/// Phase 40 (spec §24A.8): local storage for Admissions placement. Kept on this computer only, with no expiry, outside
/// the database and the Personal Sync folder. Names are never logged.
/// </summary>
public interface IPlacementStore
{
    /// <summary>Phase 43D2A: the state of the placement file, so an unreadable file is never taken for "nothing placed". Never throws.</summary>
    Task<PlacementFileStatus> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>Never throws: nothing saved returns <see cref="PlacementDefaults.Locations"/>.</summary>
    Task<IReadOnlyList<PlacementLocation>> LoadLocationsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Phase 43D2A: makes only the edit's own changes to the locations as saved at that moment, or none of them when one runs
    /// into a newer change. Throws on an I/O failure, and refuses a file that can't be read or whose ids are not unique.
    /// </summary>
    Task<PlacementLocationsEditResult> ApplyLocationsEditAsync(PlacementLocationsEdit edit, CancellationToken cancellationToken = default);

    /// <summary>Never throws: nothing saved (or an unreadable file) returns <see cref="PlacementDay.Empty"/>.</summary>
    Task<PlacementDay> LoadDayAsync(DateOnly date, CancellationToken cancellationToken = default);

    /// <summary>
    /// Phase 43D1: makes only the edit's own field changes, on the date as it is saved at that moment, in one
    /// read-change-write step that no other save in this process can interleave with. A field that no longer has the value
    /// the edit started from is not written and comes back as a conflict. Every other field and date is kept; a date left
    /// with nothing is removed. Phase 43D4A: a new Admissions One name must be allowed by the roster as saved at that same moment, or
    /// the field is not written and comes back as refused. Refuses (throws) rather than replace a file it cannot read. There is deliberately no way to
    /// save a whole date from a screen.
    /// </summary>
    Task<PlacementEditResult> ApplyEditAsync(PlacementDayEdit edit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves each given date only when it has no placement yet, in one write. Returns the dates that were saved. Same
    /// refusal rule as <see cref="ApplyEditAsync"/>. Phase 43D4A: from <paramref name="checkedFrom"/> on, names Admissions One doesn't
    /// allow at that moment are left out and reported; earlier dates are a record of what was and are kept as they are.
    /// </summary>
    Task<PlacementDaysSaved> SaveDaysIfEmptyAsync(IReadOnlyDictionary<DateOnly, PlacementDay> days, DateOnly checkedFrom = default, CancellationToken cancellationToken = default);

    /// <summary>The dates in <paramref name="from"/>..<paramref name="to"/> (inclusive) that have a placement. Never throws.</summary>
    Task<IReadOnlyDictionary<DateOnly, PlacementDay>> LoadRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>The latest date strictly before <paramref name="date"/> with a placement, or null. Never throws.</summary>
    Task<(DateOnly Date, PlacementDay Day)?> LoadMostRecentBeforeAsync(DateOnly date, CancellationToken cancellationToken = default);

    /// <summary>Every distinct name used in saved placements, most used first. Never throws.</summary>
    Task<IReadOnlyList<string>> LoadKnownNamesAsync(CancellationToken cancellationToken = default);
}
