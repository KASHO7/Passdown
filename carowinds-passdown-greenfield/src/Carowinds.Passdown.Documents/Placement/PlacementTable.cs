using System.Globalization;
using System.Net;
using System.Text;
using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Documents.Placement;

/// <summary>Phase 40 (spec §24A.6): one location row of the copied placement table.</summary>
public sealed record PlacementTableRow(string LocationId, string Location, string Open, string Close, string ColorHex);

/// <summary>Phase 40 (spec §24A.6): one Breaker / Float slot with a name.</summary>
public sealed record PlacementTableBreaker(string Slot, string Name);

/// <summary>
/// Phase 40 (spec §24A.6): the placement as it is copied — only locations with names (closed and empty locations left
/// out), in location order, then the Breaker / Float slots with names. One model for the image, the Morning Message
/// table and its plain-text lines, so they always agree.
/// </summary>
public sealed record PlacementTable(
    DateOnly Date,
    string? HoursText,
    IReadOnlyList<PlacementTableRow> Rows,
    IReadOnlyList<PlacementTableBreaker> Breakers)
{
    public const string Title = "Admissions Placement";

    public bool IsEmpty => Rows.Count == 0 && Breakers.Count == 0;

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
            if (day.For(location.Id) is not { IsClosed: false, HasNames: true } assignment)
            {
                continue;
            }

            rows.Add(new PlacementTableRow(location.Id, location.Name, assignment.Open.Trim(), assignment.Close.Trim(), colors[location.Id]));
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

    /// <summary>Plain text: "Admissions One: Open J. Rivera · Close A. Lopez", one line per location, then Breaker / Float.</summary>
    public static IReadOnlyList<string> PlainLines(PlacementTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var lines = table.Rows.Select(row => $"{row.Location}: {ShiftText(row)}").ToList();
        if (table.Breakers.Count > 0)
        {
            lines.Add($"Breaker / Float: {table.BreakersText}");
        }

        return lines;
    }

    /// <summary>
    /// The placement as an HTML table for the formatted Morning Message: header row, one row per location with its colour
    /// as a left stripe, then Breaker / Float. Inline styles only (Teams keeps few). Every value is HTML-encoded.
    /// </summary>
    public static string HtmlTable(PlacementTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        const string Cell = "padding:3px 10px;border:1px solid #D6DAE0";
        var html = new StringBuilder();
        html.Append("<table style=\"border-collapse:collapse\">");
        html.Append($"<tr><th style=\"{Cell};background:#17324D;color:#FFFFFF;text-align:left\">Location</th>");
        html.Append($"<th style=\"{Cell};background:#17324D;color:#FFFFFF;text-align:left\">Open</th>");
        html.Append($"<th style=\"{Cell};background:#17324D;color:#FFFFFF;text-align:left\">Close</th></tr>");
        foreach (var row in table.Rows)
        {
            html.Append($"<tr><td style=\"{Cell};border-left:6px solid {row.ColorHex}\"><b>{Encode(row.Location)}</b></td>");
            html.Append($"<td style=\"{Cell}\">{Encode(row.Open)}</td><td style=\"{Cell}\">{Encode(row.Close)}</td></tr>");
        }

        if (table.Breakers.Count > 0)
        {
            html.Append($"<tr><td style=\"{Cell};border-left:6px solid {BreakerColor}\"><b>Breaker / Float</b></td>");
            html.Append($"<td style=\"{Cell}\" colspan=\"2\">{Encode(table.BreakersText)}</td></tr>");
        }

        html.Append("</table>");
        return html.ToString();
    }

    private static string ShiftText(PlacementTableRow row) => (row.Open.Length, row.Close.Length) switch
    {
        ( > 0, > 0) when string.Equals(row.Open, row.Close, StringComparison.OrdinalIgnoreCase) => $"{row.Open} (all day)",
        ( > 0, > 0) => $"Open {row.Open} · Close {row.Close}",
        ( > 0, _) => $"Open {row.Open}",
        _ => $"Close {row.Close}",
    };

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
