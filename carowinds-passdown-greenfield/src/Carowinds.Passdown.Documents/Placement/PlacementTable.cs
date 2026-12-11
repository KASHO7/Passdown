using System.Globalization;
using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Documents.Placement;

/// <summary>Phase 40 (spec §24A.6): one location row of the copied placement table.</summary>
public sealed record PlacementTableRow(string LocationId, string Location, string Open, string Close, string ColorHex, bool IsClosed = false)
{
    public bool HasNames => !IsClosed && (Open.Length > 0 || Close.Length > 0);
}

/// <summary>Phase 40 (spec §24A.6): one Breaker / Float slot with a name.</summary>
public sealed record PlacementTableBreaker(string Slot, string Name);

/// <summary>
/// Phase 40 (spec §24A.6, redesign 2026-12-10): the placement as it is copied — every location that is not hidden, in
/// location order (closed ones marked, unfilled ones with empty names; a hidden location only when it has names), then the
/// Breaker / Float slots with names. One model for the picture wherever it is copied.
/// </summary>
public sealed record PlacementTable(
    DateOnly Date,
    string? HoursText,
    IReadOnlyList<PlacementTableRow> Rows,
    IReadOnlyList<PlacementTableBreaker> Breakers)
{
    public const string Title = "Admissions Placement";

    /// <summary>True when no location and no Breaker / Float slot has a name: there is nothing to copy.</summary>
    public bool IsEmpty => !Rows.Any(r => r.HasNames) && Breakers.Count == 0;

    public string DateText => Date.ToString("dddd, MMMM d, yyyy", CultureInfo.GetCultureInfo("en-US"));

    public string BreakersText => string.Join(" · ", Breakers.Select(b => $"{b.Slot} {b.Name}"));
}

/// <summary>Phase 40 (spec §24A.6): builds the copied placement table. Pure; no I/O.</summary>
public static class PlacementTableBuilder
{
    /// <summary>
    /// The workbook's own row colours for the default locations (the "ethos" of the Excel placement), used as each row's
    /// stripe and a light tint. Locations added later take colours from <see cref="ExtraColors"/> in turn.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> DefaultColors = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["admissions-one"] = "#F4B084",
        ["access-control"] = "#C9C9C9",
        ["guest-services"] = "#FFD966",
        ["waterpark-gate"] = "#9BC2E6",
        ["toll-plaza"] = "#A9D08E",
        ["sales"] = "#8EA9DB",
        ["south-gate"] = "#BFBFBF",
        ["guest-experience"] = "#B4C6E7",
        ["lost-and-found"] = "#F8CBAD",
        ["training"] = "#BDD7EE",
        ["administration"] = "#8497B0",
    };

    private static readonly string[] ExtraColors = ["#C5B0D5", "#9DD9D2", "#F2C6DE", "#D9D2A6", "#A7C7E7"];

    public const string BreakerColor = "#C6E0B4";

    public static PlacementTable Build(DateOnly date, string? hoursText, IReadOnlyList<PlacementLocation> locations, PlacementDay day)
    {
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(day);

        var colors = ColorsFor(locations);
        var rows = new List<PlacementTableRow>();
        foreach (var location in locations)
        {
            var assignment = day.For(location.Id);
            if (location.IsHidden && assignment is not { IsClosed: false, HasNames: true })
            {
                continue;
            }

            rows.Add(assignment is { IsClosed: true }
                ? new PlacementTableRow(location.Id, location.Name, string.Empty, string.Empty, colors[location.Id], IsClosed: true)
                : new PlacementTableRow(location.Id, location.Name, assignment?.Open.Trim() ?? string.Empty, assignment?.Close.Trim() ?? string.Empty, colors[location.Id]));
        }

        var breakers = day.Breakers
            .Select((name, index) => new PlacementTableBreaker(PlacementDay.BreakerSlotLabels[index], name.Trim()))
            .Where(b => b.Name.Length > 0)
            .ToArray();

        return new PlacementTable(date, string.IsNullOrWhiteSpace(hoursText) ? null : hoursText.Trim(), rows, breakers);
    }

    /// <summary>Each location's colour: the workbook's for the default locations, then the extra colours in turn.</summary>
    public static IReadOnlyDictionary<string, string> ColorsFor(IReadOnlyList<PlacementLocation> locations)
    {
        ArgumentNullException.ThrowIfNull(locations);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var extra = 0;
        foreach (var location in locations)
        {
            result.TryAdd(location.Id, DefaultColors.TryGetValue(location.Id, out var known) ? known : ExtraColors[extra++ % ExtraColors.Length]);
        }

        return result;
    }
}
