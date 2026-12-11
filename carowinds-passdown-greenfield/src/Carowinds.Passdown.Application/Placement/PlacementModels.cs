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

    /// <summary>A new, unused id for a location added by the user.</summary>
    public static string NewLocationId(IEnumerable<PlacementLocation> existing)
    {
        var used = existing.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        for (var n = 1; ; n++)
        {
            var id = $"custom-{n}";
            if (!used.Contains(id))
            {
                return id;
            }
        }
    }
}

/// <summary>
/// Phase 40 (spec §24A.8): local storage for Admissions placement. Kept on this computer only, with no expiry, outside
/// the database and the Personal Sync folder. Names are never logged.
/// </summary>
public interface IPlacementStore
{
    /// <summary>Never throws: nothing saved returns <see cref="PlacementDefaults.Locations"/>.</summary>
    Task<IReadOnlyList<PlacementLocation>> LoadLocationsAsync(CancellationToken cancellationToken = default);

    /// <summary>Writes atomically; may throw on an I/O failure or when the existing file cannot be read safely.</summary>
    Task SaveLocationsAsync(IReadOnlyList<PlacementLocation> locations, CancellationToken cancellationToken = default);

    /// <summary>Never throws: nothing saved (or an unreadable file) returns <see cref="PlacementDay.Empty"/>.</summary>
    Task<PlacementDay> LoadDayAsync(DateOnly date, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves one date atomically. Saving an empty day removes the date. Every other date is kept as it is. Refuses (throws)
    /// rather than replace a file it cannot read, so saved history is never lost.
    /// </summary>
    Task SaveDayAsync(DateOnly date, PlacementDay day, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves each given date only when it has no placement yet, in one write. Returns the dates that were saved. Same
    /// refusal rule as <see cref="SaveDayAsync"/>.
    /// </summary>
    Task<IReadOnlyList<DateOnly>> SaveDaysIfEmptyAsync(IReadOnlyDictionary<DateOnly, PlacementDay> days, CancellationToken cancellationToken = default);

    /// <summary>The dates in <paramref name="from"/>..<paramref name="to"/> (inclusive) that have a placement. Never throws.</summary>
    Task<IReadOnlyDictionary<DateOnly, PlacementDay>> LoadRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>The latest date strictly before <paramref name="date"/> with a placement, or null. Never throws.</summary>
    Task<(DateOnly Date, PlacementDay Day)?> LoadMostRecentBeforeAsync(DateOnly date, CancellationToken cancellationToken = default);

    /// <summary>Every distinct name used in saved placements, most used first. Never throws.</summary>
    Task<IReadOnlyList<string>> LoadKnownNamesAsync(CancellationToken cancellationToken = default);
}
