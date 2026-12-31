using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>RC.19 Stage 9 (spec §24A.7): one line of the import preview.</summary>
public sealed record PlacementImportRow(string Location, string Opening, string Closing, bool IsFound)
{
    public bool IsMissing => !IsFound;

    public string AccessibleName => IsFound ? $"{Location}. Opening: {Opening}. Closing: {Closing}." : $"{Location}: {Opening}.";

    /// <summary>Every location of this computer in its order, then Breaker / Float; and what the sheet has that isn't imported.</summary>
    public static (IReadOnlyList<PlacementImportRow> Rows, IReadOnlyList<string> Notes) Describe(PlacementWorkbookReadResult result, IReadOnlyList<PlacementLocation> locations)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(locations);
        var found = result.Locations.ToDictionary(l => l.LocationId, StringComparer.Ordinal);
        var rows = locations.Where(l => !l.IsHidden || found.ContainsKey(l.Id)).Select(l => found.TryGetValue(l.Id, out var at)
            ? new PlacementImportRow(l.Name, Field(at.OpenColumn, at.OpenDates), Field(at.CloseColumn, at.CloseDates), true)
            : new PlacementImportRow(l.Name, "Not found in this sheet", string.Empty, false)).ToList();
        rows.Add(result.BreakerColumns is { } columns
            ? new PlacementImportRow("Breaker / Float", Field(columns, result.BreakerDates), string.Empty, true)
            : new PlacementImportRow("Breaker / Float", "Not found in this sheet", string.Empty, false));

        var notes = result.SkippedColumns.Select(c => c.Heading.Length == 0
            ? $"Column {c.Column}, which has no heading: text on {Dates(c.Dates)}"
            : $"Column {c.Column}, under “{c.Heading}”: text on {Dates(c.Dates)}").ToList();
        notes.AddRange(result.UnmatchedColumns.Where(h => result.SkippedColumns.All(c => c.Heading != h)).Select(h => $"“{h}”: not a location here, and nothing is under it"));
        if (result.RowsWithoutDate.Count > 0)
        {
            var some = string.Join(", ", result.RowsWithoutDate.Take(5)) + (result.RowsWithoutDate.Count > 5 ? " and more" : string.Empty);
            notes.Add(result.RowsWithoutDate.Count == 1 ? $"Row {some}: it has names but no date in column A" : $"{result.RowsWithoutDate.Count} rows with names but no date in column A: rows {some}");
        }

        if (result.RepeatedDates.Count > 0)
        {
            notes.Add($"{Dates(result.RepeatedDates.Count)} in the sheet more than once: only the lowest row is used");
        }

        return (rows, notes);
    }

    private static string Field(string? column, int dates) => column is null ? "No column"
        : $"{(column.Contains('–', StringComparison.Ordinal) ? "Columns" : "Column")} {column}: {(dates == 0 ? "no names" : Dates(dates))}";

    private static string Dates(int count) => count == 1 ? "1 date" : $"{count} dates";
}
