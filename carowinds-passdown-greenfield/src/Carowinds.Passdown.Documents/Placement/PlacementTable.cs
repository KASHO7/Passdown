using System.Globalization;
using System.Text.RegularExpressions;
using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Documents.Placement;

/// <summary>
/// Phase 40C (spec §24A.6): one location panel of the placement picture — a location with at least one name. A location
/// with names that its rule closes on this date stays a panel (owner decision D6: staff are never hidden), with
/// <see cref="IsRuleConflict"/> set so the editor can point it out.
/// </summary>
public sealed record PlacementTableRow(
    string LocationId,
    string Location,
    string Open,
    string Close,
    string ColorHex,
    bool IsRuleConflict = false)
{
    /// <summary>The name without a trailing "(1220)" location number.</summary>
    public string DisplayName => PlacementTableBuilder.SplitNumber(Location).Name;

    /// <summary>The location number ("1220"), or null.</summary>
    public string? Number => PlacementTableBuilder.SplitNumber(Location).Number;

    public bool HasNames => Open.Length > 0 || Close.Length > 0;
}

/// <summary>Phase 40C (spec §24A.6): a location closed on the date — by the date's Closed choice, an exception or its rule.</summary>
public sealed record PlacementTableClosedLocation(string LocationId, string Location, string ColorHex, bool IsAutomatic)
{
    public string DisplayName => PlacementTableBuilder.SplitNumber(Location).Name;

    public string? Number => PlacementTableBuilder.SplitNumber(Location).Number;
}

/// <summary>Phase 40 (spec §24A.6): one Breaker / Float slot with a name.</summary>
public sealed record PlacementTableBreaker(string Slot, string Name);

/// <summary>
/// Phase 40C (spec §24A.6): the placement as it is pictured, wherever it is copied (Placement's Copy Image and preview,
/// and the Morning Message). Panels for the locations with names, in location order; the closed locations (explicit or
/// automatic) as a compact list; the Breaker / Float slots that have names. Empty locations that are not closed are left
/// out — a missing name is never shown as Closed.
/// </summary>
public sealed record PlacementTable(
    DateOnly Date,
    PlacementParkDay Park,
    IReadOnlyList<PlacementTableRow> Rows,
    IReadOnlyList<PlacementTableClosedLocation> ClosedLocations,
    IReadOnlyList<PlacementTableBreaker> Breakers)
{
    public const string Title = "Admissions Placement";

    /// <summary>True when no location and no Breaker / Float slot has a name: there is nothing to copy.</summary>
    public bool IsEmpty => Rows.Count == 0 && Breakers.Count == 0;

    public string DateText => Date.ToString("dddd, MMMM d, yyyy", CultureInfo.GetCultureInfo("en-US"));

    /// <summary>The effective hours ("12:00 PM – 8:00 PM"), or null when the park is closed or its hours are not known.</summary>
    public string? HoursText => Park.IsOperating ? Park.HoursText : null;

    /// <summary>The header's main hours line: the hours, "Park closed", or why the hours are not known.</summary>
    public string HoursLine => Park.IsOperating && Park.HoursText is null && Park.KindText is not null ? "Hours not set" : Park.ShortText;

    /// <summary>
    /// The header's second line, only when something applies: Private buyout / Manual hours and changed Avenue / North
    /// Gate openings. Null on an ordinary day.
    /// </summary>
    public string? DetailLine
    {
        get
        {
            var parts = new List<string>();
            if (Park.KindText is { } kind)
            {
                parts.Add(kind);
            }

            parts.AddRange(Park.GateOverrideNotes);
            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }

    public string BreakersText => string.Join(" · ", Breakers.Select(b => $"{b.Slot} {b.Name}"));

    /// <summary>How many columns of panels the picture uses: two, or three for a large placement.</summary>
    public int ColumnCount => Rows.Count > 8 ? 3 : 2;
}

/// <summary>Phase 40 / 40C (spec §24A.6): builds the pictured placement. Pure; no I/O.</summary>
public static partial class PlacementTableBuilder
{
    /// <summary>
    /// The workbook's own row colours for the default locations (the "ethos" of the Excel placement). Locations added later
    /// take colours from <see cref="ExtraColors"/> in turn; since Phase 40C the colour each location gets is stored once.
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

    /// <summary>
    /// The picture of <paramref name="day"/> on <paramref name="date"/>. Each location's status comes from
    /// <see cref="PlacementLocationRuleEvaluator"/> with <paramref name="rules"/> and the date's effective park operation.
    /// Hidden locations appear only when they have names (or the date's own Closed choice).
    /// </summary>
    public static PlacementTable Build(
        DateOnly date,
        PlacementParkDay park,
        IReadOnlyList<PlacementLocation> locations,
        PlacementDay day,
        PlacementRuleSet? rules = null)
    {
        ArgumentNullException.ThrowIfNull(park);
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(day);
        rules ??= PlacementRuleSet.Empty;

        var colors = ColorsFor(locations, rules);
        var rows = new List<PlacementTableRow>();
        var closed = new List<PlacementTableClosedLocation>();
        foreach (var location in locations)
        {
            var assignment = day.For(location.Id);
            var open = assignment is { IsClosed: false } ? assignment.Open.Trim() : string.Empty;
            var close = assignment is { IsClosed: false } ? assignment.Close.Trim() : string.Empty;
            var hasNames = open.Length > 0 || close.Length > 0;
            if (location.IsHidden && !hasNames && assignment is not { IsClosed: true })
            {
                continue;
            }

            var state = PlacementLocationRuleEvaluator.Evaluate(location.Id, date, park, rules, closedOnDate: assignment is { IsClosed: true });
            if (hasNames)
            {
                rows.Add(new PlacementTableRow(location.Id, location.Name, open, close, colors[location.Id], IsRuleConflict: state.IsClosed));
            }
            else if (state.IsClosed && !location.IsHidden || assignment is { IsClosed: true })
            {
                closed.Add(new PlacementTableClosedLocation(location.Id, location.Name, colors[location.Id], state.IsAutomaticallyClosed));
            }
        }

        var breakers = day.Breakers
            .Select((name, index) => new PlacementTableBreaker(PlacementDay.BreakerSlotLabels[index], name.Trim()))
            .Where(b => b.Name.Length > 0)
            .ToArray();

        return new PlacementTable(date, park, rows, closed, breakers);
    }

    /// <summary>
    /// Phase 40C: each location's stored colour (<see cref="PlacementRuleSet"/>), or — for a location with none stored yet —
    /// the colour <see cref="ColorsFor(IReadOnlyList{PlacementLocation})"/> gives it.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ColorsFor(IReadOnlyList<PlacementLocation> locations, PlacementRuleSet? rules)
    {
        var computed = ColorsFor(locations);
        if (rules is null)
        {
            return computed;
        }

        return computed.ToDictionary(pair => pair.Key, pair => rules.For(pair.Key)?.ColorHex ?? pair.Value, StringComparer.Ordinal);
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

    /// <summary>"Access Control (1220)" → ("Access Control", "1220"); a name without a number is returned as it is.</summary>
    public static (string Name, string? Number) SplitNumber(string location)
    {
        var match = NumberSuffix().Match(location ?? string.Empty);
        return match.Success ? (match.Groups["name"].Value, match.Groups["number"].Value) : (location ?? string.Empty, null);
    }

    [GeneratedRegex(@"^(?<name>.*\S)\s*\((?<number>\d{3,5})\)\s*$")]
    private static partial Regex NumberSuffix();
}
