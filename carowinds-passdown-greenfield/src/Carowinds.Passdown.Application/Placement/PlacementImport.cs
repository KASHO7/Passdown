namespace Carowinds.Passdown.Application.Placement;

/// <summary>Phase 40 (spec §24A.7): what one year's sheet of the placement workbook contained.</summary>
public sealed record PlacementWorkbookReadResult(
    string SheetName,
    IReadOnlyDictionary<DateOnly, PlacementDay> Days,
    IReadOnlyList<string> UnmatchedColumns,
    IReadOnlyList<string> AvailableSheets)
{
    /// <summary>RC.19 Stage 9: the locations found in the sheet, in its order, with where their names were read from.</summary>
    public IReadOnlyList<PlacementWorkbookLocation> Locations { get; init; } = [];

    /// <summary>RC.19 Stage 9: the Breaker / Float columns ("X–AA"), or null when the sheet has none.</summary>
    public string? BreakerColumns { get; init; }

    public int BreakerDates { get; init; }

    /// <summary>RC.19 Stage 9: columns with text on dated rows that no field here takes in.</summary>
    public IReadOnlyList<PlacementWorkbookSkippedColumn> SkippedColumns { get; init; } = [];

    /// <summary>RC.19 Stage 9: rows with names whose first column has no date that can be read.</summary>
    public IReadOnlyList<int> RowsWithoutDate { get; init; } = [];

    /// <summary>RC.19 Stage 9: dates that are in the sheet more than once; the lowest row is the one read.</summary>
    public IReadOnlyList<DateOnly> RepeatedDates { get; init; } = [];

    public bool HasDays => Days.Count > 0;

    public DateOnly? FirstDate => Days.Count == 0 ? null : Days.Keys.Min();

    public DateOnly? LastDate => Days.Count == 0 ? null : Days.Keys.Max();
}

/// <summary>RC.19 Stage 9: one location's columns in the sheet. A column is null when the sheet has none for that field.</summary>
public sealed record PlacementWorkbookLocation(string LocationId, string Heading, string? OpenColumn, string? CloseColumn, int OpenDates, int CloseDates);

/// <summary>RC.19 Stage 9: a column that isn't imported. <paramref name="Heading"/> is empty when it has none.</summary>
public sealed record PlacementWorkbookSkippedColumn(string Column, string Heading, int Dates);

/// <summary>
/// Phase 40 (spec §24A.7): reads Admissions placement from an <c>.xlsx</c> workbook without changing it. Only stored cell
/// values are read; formulas are not evaluated.
/// </summary>
public interface IPlacementWorkbookReader
{
    /// <summary>
    /// Reads the sheet named <paramref name="sheetName"/> (or, when null, the sheet named after the newest year).
    /// Throws <see cref="InvalidDataException"/> when the file is not a readable workbook or has no such sheet.
    /// Cell text is never logged.
    /// </summary>
    Task<PlacementWorkbookReadResult> ReadAsync(
        string path,
        string? sheetName,
        IReadOnlyList<PlacementLocation> locations,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Phase 40 (spec §24A.7): matches workbook column headers to locations ("Access Control" → "Access Control (1220)").
/// RC.19 Stage 9: the number may stand before or after the name, "Admissions" may stand before it, and a location renamed
/// here is still found by its original name or number. A heading that fits two locations equally matches neither.
/// </summary>
public static partial class PlacementLocationMatcher
{
    private const string Prefix = "admissions";

    public static PlacementLocation? Match(string header, IReadOnlyList<PlacementLocation> locations)
    {
        var key = Normalize(header);
        if (key.Length == 0)
        {
            return null;
        }

        var (core, number) = (Core(header), Number(header));
        return locations.FirstOrDefault(l => Normalize(l.Name) == key)
            ?? Only(locations, l => core.Length > 0 && Core(l.Name) == core)
            ?? Only(locations, l => core.Length > 0 && OriginalName(l) is { } name && Core(name) == core)
            ?? Only(locations, l => number is not null && (Number(l.Name) ?? Number(OriginalName(l))) == number)
            ?? Only(locations, l => StartsAlike(key, Normalize(l.Name)) || StartsAlike(core, Core(l.Name)));
    }

    private static PlacementLocation? Only(IReadOnlyList<PlacementLocation> locations, Func<PlacementLocation, bool> fits)
    {
        var found = locations.Where(fits).Take(2).ToArray();
        return found.Length == 1 ? found[0] : null;
    }

    private static bool StartsAlike(string one, string other) =>
        one.Length >= 4 && other.Length >= 4 && (one.StartsWith(other, StringComparison.Ordinal) || other.StartsWith(one, StringComparison.Ordinal));

    private static string? OriginalName(PlacementLocation location) => PlacementDefaults.Locations.FirstOrDefault(d => d.Id == location.Id)?.Name;

    private static string? Number(string? text) => text is null ? null : NumberPattern().Match(text) is { Success: true } match ? match.Value : null;

    /// <summary>The name without its four-digit number and without "Admissions" in front.</summary>
    private static string Core(string text)
    {
        var key = Normalize(NumberPattern().Replace(text.Replace("(", " (", StringComparison.Ordinal), " ").Replace("( )", " ", StringComparison.Ordinal));
        return key.Length > Prefix.Length && key.StartsWith(Prefix, StringComparison.Ordinal) ? key[Prefix.Length..] : key;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<!\d)\d{4}(?!\d)")]
    private static partial System.Text.RegularExpressions.Regex NumberPattern();

    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = text.Trim();
        var paren = value.IndexOf('(', StringComparison.Ordinal);
        if (paren > 0)
        {
            value = value[..paren];
        }

        var chars = value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray();
        return new string(chars);
    }
}
