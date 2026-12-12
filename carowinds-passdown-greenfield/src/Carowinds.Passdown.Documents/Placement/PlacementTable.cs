using System.Globalization;
using System.Text.RegularExpressions;
using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Documents.Placement;

/// <summary>
/// Phase 40C / 40E (spec §24A.6): one row of the placement picture's assignment list — a location with names (or text such
/// as "Closed" typed into a field), or a location the user closed for this date (<see cref="IsClosedForDate"/>, shown as
/// Closed in both columns). A location with names that its rule closes on this date stays a row (owner decision D6:
/// staff are never hidden), with <see cref="IsRuleConflict"/> set so the editor can point it out.
/// </summary>
public sealed record PlacementTableRow(
    string LocationId,
    string Location,
    string Open,
    string Close,
    string ColorHex,
    bool IsRuleConflict = false,
    bool IsClosedForDate = false)
{
    /// <summary>The name without a trailing "(1220)" location number.</summary>
    public string DisplayName => PlacementTableBuilder.SplitNumber(Location).Name;

    /// <summary>The location number ("1220"), or null.</summary>
    public string? Number => PlacementTableBuilder.SplitNumber(Location).Number;

    /// <summary>Some text in Open or Close (people, or a typed status such as "Closed").</summary>
    public bool HasNames => Open.Length > 0 || Close.Length > 0;

    /// <summary>The Open field as shown: one line per person ("A / B" and "A, B" are two lines), in the order typed.</summary>
    public IReadOnlyList<string> OpenLines => PlacementTable.Lines(Open);

    public IReadOnlyList<string> CloseLines => PlacementTable.Lines(Close);
}

/// <summary>Phase 40 (spec §24A.6): one Breaker / Float field with a name, with its editor slot (kept for order only; the picture shows no slot labels).</summary>
public sealed record PlacementTableBreaker(string Slot, string Name);

/// <summary>
/// Phase 40C / 40E (spec §24A.6): the placement as it is pictured, wherever it is copied (Placement's Copy Picture and
/// preview, and the Morning Message). One continuous list in location order: the locations with names, and the locations
/// the user closed for this date. Automatically closed locations (rules, seasons, exceptions) and empty locations are
/// left out — a missing name is never shown as Closed. The Breaker / Float fields that have names, in field order.
/// </summary>
public sealed partial record PlacementTable(
    DateOnly Date,
    PlacementParkDay Park,
    IReadOnlyList<PlacementTableRow> Rows,
    IReadOnlyList<PlacementTableBreaker> Breakers)
{
    public const string Kicker = "Carowinds · Admissions Placement";

    private static readonly CultureInfo UnitedStates = CultureInfo.GetCultureInfo("en-US");

    /// <summary>True when no location and no Breaker / Float field has a name: there is nothing to copy (a closure alone is not a placement).</summary>
    public bool IsEmpty => !Rows.Any(r => r.HasNames && !r.IsClosedForDate) && Breakers.Count == 0;

    /// <summary>
    /// The picture's title: the full date ("Saturday, December 12, 2026"). Owner decision 2026-12-11: the date, not
    /// "Today's" / "Tomorrow's" / the weekday's, so a picture read later still says which day it is.
    /// </summary>
    public string Title => DateText;

    public string DateText => Date.ToString("dddd, MMMM d, yyyy", UnitedStates);

    /// <summary>The effective hours ("12:00 PM – 8:00 PM"), or null when the park is closed or its hours are not known.</summary>
    public string? HoursText => Park.IsOperating ? Park.HoursText : null;

    /// <summary>The header's main hours line: the hours, "Park closed", or why the hours are not known.</summary>
    public string HoursLine => Park.IsOperating && Park.HoursText is null && Park.KindText is not null ? "Hours not set" : Park.ShortText;

    /// <summary>The hours line with whole hours shortened ("12:00 PM – 9:00 PM" → "12 PM – 9 PM"); other text unchanged.</summary>
    public string CompactHoursLine => WholeHour().Replace(HoursLine, "$1 ");

    /// <summary>True when <see cref="HoursLine"/> is the park's hours (so the header labels it "Park hours").</summary>
    public bool HasHours => HoursText is not null;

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

    /// <summary>Every breaker as an equal assignment: each field's people in field order ("A / B" in one field is two names).</summary>
    public IReadOnlyList<string> BreakerNames => Breakers.SelectMany(b => Lines(b.Name)).ToArray();

    /// <summary>A field's people, one per entry: split on "/" and ",", trimmed, blanks dropped, order kept.</summary>
    public static IReadOnlyList<string> Lines(string? text) =>
        (text ?? string.Empty).Split(['/', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The word "Closed" typed as a status (not a person).</summary>
    public static bool IsClosedWord(string? text) => string.Equals(text?.Trim(), "Closed", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"(\d{1,2}):00\s")]
    private static partial Regex WholeHour();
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

    /// <summary>
    /// The picture of <paramref name="day"/> on <paramref name="date"/> (Phase 40E). A location appears when it has text
    /// in Open or Close, or when the date's own Closed choice is set (the user closed it for this date — shown Closed in
    /// both columns). A location closed by its rule, a season or an exception, with no names, is left out. Each location's
    /// status comes from <see cref="PlacementLocationRuleEvaluator"/> only to flag names on a rule-closed location.
    /// <paramref name="today"/> words the title (Today's / Tomorrow's / the weekday's).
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
        foreach (var location in locations)
        {
            var assignment = day.For(location.Id);
            if (assignment is { IsClosed: true })
            {
                rows.Add(new PlacementTableRow(location.Id, location.Name, "Closed", "Closed", colors[location.Id], IsClosedForDate: true));
                continue;
            }

            var open = (assignment?.Open ?? string.Empty).Trim();
            var close = (assignment?.Close ?? string.Empty).Trim();
            if (open.Length == 0 && close.Length == 0)
            {
                continue;
            }

            var hasPeople = PlacementEligibility.Names(open).Count > 0 || PlacementEligibility.Names(close).Count > 0;
            var state = PlacementLocationRuleEvaluator.Evaluate(location.Id, date, park, rules);
            rows.Add(new PlacementTableRow(location.Id, location.Name, open, close, colors[location.Id], IsRuleConflict: hasPeople && state.IsClosed));
        }

        var breakers = day.Breakers
            .Select((name, index) => new PlacementTableBreaker(PlacementDay.BreakerSlotLabels[index], name.Trim()))
            .Where(b => b.Name.Length > 0)
            .ToArray();

        return new PlacementTable(date, park, rows, breakers);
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
