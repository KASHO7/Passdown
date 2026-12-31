using Avalonia.Media;
using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Desktop.ViewModels;

public sealed record PlacementInsightsPeriodOption(string Label, PlacementInsightsPeriodKind Kind)
{
    public override string ToString() => Label;
}

/// <summary>A line of the list of Names to check.</summary>
public sealed record PlacementInsightsListItem(string Id, string Name, string Value, string AutomationName)
{

    /// <summary>What typing a letter in the list looks for.</summary>
    public override string ToString() => Name;
}

/// <summary>The dates of one period in a line; <see cref="IsCurrent"/> marks the chosen period's.</summary>
public sealed record PlacementInsightsCell(PlacementInsightsPeriodKind Kind, int Dates, string Text, bool IsCurrent)
{
    public bool IsZero => Dates == 0;
}

/// <summary>A line with the dates of all four periods side by side: 30 days, 90 days, this year, all saved.</summary>
public abstract record PlacementInsightsCounted(string Name, IReadOnlyList<PlacementInsightsCell> Counts)
{
    protected static IReadOnlyList<PlacementInsightsCell> NoCounts { get; } =
        [.. Enum.GetValues<PlacementInsightsPeriodKind>().Select(k => new PlacementInsightsCell(k, 0, string.Empty, false))];

    public IBrush? Brush { get; init; }

    public bool HasBrush => Brush is not null;

    public string LastText { get; init; } = string.Empty;

    public bool HasLast { get; init; }

    public string AutomationName { get; init; } = string.Empty;

    /// <summary>The chosen period's dates.</summary>
    public int Dates => Counts.Single(c => c.IsCurrent).Dates;
}

/// <summary>One person or location of the list on the left, or (without <see cref="Id"/>) a group's heading, which can't be selected.</summary>
public sealed record PlacementInsightsSummary(string? Id, string Name, IReadOnlyList<PlacementInsightsCell> Counts) : PlacementInsightsCounted(Name, Counts)
{
    public static PlacementInsightsSummary Heading(string title) => new(null, title, NoCounts) { AutomationName = title };

    public bool IsHeading => Id is null;

    public bool IsItem => Id is not null;

    /// <summary>Where the person was, or who was there, on the most dates of the chosen period; or why there is nobody.</summary>
    public string MostText { get; init; } = string.Empty;

    /// <summary>"72 of 120".</summary>
    public string? MostCountText { get; init; }

    public bool HasMost => MostCountText is not null;

    /// <summary>That part of the dates, 0 to 1.</summary>
    public double Share { get; init; }

    /// <summary>"7 of 9": the locations a person was at, or the active people who were at a location, of those possible.</summary>
    public string UsedText { get; init; } = string.Empty;

    public string? AgoText { get; init; }

    /// <summary>What typing a letter in the list looks for.</summary>
    public override string ToString() => Name;
}

/// <summary>One month of "This year so far".</summary>
public sealed record PlacementInsightsMonth(string Label, string CountText, double BarHeight, bool IsPast)
{
    public const double Highest = 34;

    public double Opacity => IsPast ? 1 : 0.6;
}

/// <summary>The right-hand side of People and Locations: this year so far, then a line for each location or person.</summary>
public sealed record PlacementInsightsDetail(
    string Title, string? Subtitle, string Summary, IReadOnlyList<PlacementInsightsRow> Rows,
    string YearText, string YearUnit, string YearSpan, IReadOnlyList<PlacementInsightsMonth> Months, string YearAutomationName);

/// <summary>One line of that table: a location of a person, or a person at a location.</summary>
public sealed record PlacementInsightsRow(string Id, string Name, IReadOnlyList<PlacementInsightsCell> Counts, DateOnly? LastEver, string? Reason) : PlacementInsightsCounted(Name, Counts)
{
    public const string UnresolvedId = "/names";

    public bool IsUnresolved => Id == UnresolvedId;

    /// <summary>Instead of zeros, why there can't be any.</summary>
    public bool HasReason => Reason is not null;

    public bool HasCounts => Reason is null;

    public bool IsZero => Dates == 0;

    public bool IsInactive { get; init; }

    /// <summary>Its dates against the table's largest number, 0 to 1.</summary>
    public double Share { get; init; }

    public string SplitText { get; init; } = string.Empty;

    /// <summary>The name in the line below the table, where there is room to say more.</summary>
    public string FullName { get; init; } = Name;
}

public sealed record PlacementInsightsDateLink(DateOnly Date, string Text, string Shift)
{
    public string AutomationName => $"Open {Text} in Day view, {Shift}";
}

public sealed record PlacementInsightsNameDetail(string Title, string Summary, IReadOnlyList<PlacementInsightsNameRow> Rows);

public sealed record PlacementInsightsNameRow(DateOnly Date, string DateText, string Place, string Shift)
{
    public string AutomationName => $"Open {DateText} in Day view, {Place}, {Shift}";
}
