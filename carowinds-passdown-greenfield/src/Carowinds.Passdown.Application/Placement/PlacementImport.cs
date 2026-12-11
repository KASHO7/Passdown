namespace Carowinds.Passdown.Application.Placement;

/// <summary>Phase 40 (spec §24A.7): what one year's sheet of the placement workbook contained.</summary>
public sealed record PlacementWorkbookReadResult(
    string SheetName,
    IReadOnlyDictionary<DateOnly, PlacementDay> Days,
    IReadOnlyList<string> UnmatchedColumns,
    IReadOnlyList<string> AvailableSheets)
{
    public bool HasDays => Days.Count > 0;

    public DateOnly? FirstDate => Days.Count == 0 ? null : Days.Keys.Min();

    public DateOnly? LastDate => Days.Count == 0 ? null : Days.Keys.Max();
}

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

/// <summary>Phase 40 (spec §24A.7): matches workbook column headers to locations ("Access Control" → "Access Control (1220)").</summary>
public static class PlacementLocationMatcher
{
    /// <summary>The location whose name, ignoring case, punctuation spacing and a trailing "(1234)" code, matches.</summary>
    public static PlacementLocation? Match(string header, IReadOnlyList<PlacementLocation> locations)
    {
        var key = Normalize(header);
        if (key.Length == 0)
        {
            return null;
        }

        return locations.FirstOrDefault(l => Normalize(l.Name) == key)
            ?? (key.Length < 4
                ? null
                : locations.FirstOrDefault(l => Normalize(l.Name).StartsWith(key, StringComparison.Ordinal) || key.StartsWith(Normalize(l.Name), StringComparison.Ordinal)));
    }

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
