using Avalonia.Media;
using Carowinds.Passdown.Application.Placement;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Carowinds.Passdown.Desktop.ViewModels;

public sealed record PlacementInsightsPeriodOption(string Label, PlacementInsightsPeriodKind Kind)
{
    public override string ToString() => Label;
}

public sealed record PlacementInsightsGapOption(int Days)
{
    public string Label => $"Gap after {Days} days";

    public override string ToString() => Label;
}

/// <summary>A line of a list on the left: a person, location or name, or (without <see cref="Id"/>) a heading that can't be selected.</summary>
public sealed record PlacementInsightsListItem(string? Id, string Name, string Value, string AutomationName, IBrush? Brush = null)
{
    public static PlacementInsightsListItem Heading(string title, string value) => new(null, title, value, title);

    public bool IsHeading => Id is null;

    public bool IsItem => Id is not null;

    public bool HasBrush => Brush is not null;

    /// <summary>What typing a letter in the list looks for.</summary>
    public override string ToString() => Name;
}

/// <summary>The right-hand side of People and Locations.</summary>
public sealed record PlacementInsightsDetail(
    string Title, string? Subtitle, string Summary, IReadOnlyList<PlacementInsightsRow> Rows, IReadOnlyList<string> AxisLabels, int Most, string PeriodText);

/// <summary>One line of that table: a location of a person, or a person at a location.</summary>
public sealed record PlacementInsightsRow(string Id, string Name, IBrush? Brush, int Dates, DateOnly? LastEver, IReadOnlyList<int> Bars, string? Reason)
{
    public const string UnresolvedId = "/names";

    public bool IsUnresolved => Id == UnresolvedId;

    public bool HasBrush => Brush is not null;

    /// <summary>Instead of bars and zeros, why there can't be any.</summary>
    public bool HasReason => Reason is not null;

    public bool HasCounts => Reason is null;

    /// <summary>No number where there can't be one, keeping its room.</summary>
    public double CountOpacity => HasReason ? 0 : 1;

    public bool IsZero => Dates == 0;

    public bool IsInactive { get; init; }

    /// <summary>The Breaker / Float line under its own heading.</summary>
    public bool IsBreaker { get; init; }

    public string DatesText { get; init; } = string.Empty;

    public string OpeningText { get; init; } = string.Empty;

    public string ClosingText { get; init; } = string.Empty;

    public string SplitText { get; init; } = string.Empty;

    public PlacementRecency Recency { get; init; }

    public string LastText { get; init; } = string.Empty;

    public string? AgoText { get; init; }

    public string AutomationName { get; init; } = string.Empty;
}

/// <summary>A person and their last saved date at a location.</summary>
public sealed record PlacementInsightsLastPlaced(string Name, DateOnly? Date, string LastText, string? AgoText, PlacementRecency Recency, string AutomationName)
{
    public bool HasDate => Date is not null;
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

public sealed record PlacementMatrixColumn(PlacementInsightsPlace Place, string Name, string ShortName, IBrush? Brush)
{
    public const double Width = 74;

    public const double WidthWithYear = 88;

    /// <summary>Only for the narrow heading; the line below the matrix has the whole name.</summary>
    internal static string Short(string name) => name.Replace("Administration", "Admin.", StringComparison.Ordinal);
}

/// <summary><see cref="IsPossible"/> false: today's rules don't let this person be placed there, and they never were.</summary>
public sealed record PlacementMatrixCell(PlacementInsightsCount Count, string? CountText, string? DateText, bool IsRecent, bool IsPossible);

/// <summary>A person's line, or (without <see cref="Id"/>) a group heading.</summary>
public sealed record PlacementMatrixRow(string? Id, string Name, IReadOnlyList<PlacementMatrixCell> Cells, string AutomationName)
{
    public static PlacementMatrixRow Heading(string title) => new(null, title, [], title);

    public bool IsHeading => Id is null;

    public bool IsPerson => Id is not null;

    public override string ToString() => Name;
}

/// <summary>One location in Gaps: how long ago its possible people were last placed there.</summary>
public sealed partial class PlacementGapRow(
    string id, string name, IBrush? brush,
    IReadOnlyList<PlacementInsightsLastPlaced> recent, IReadOnlyList<PlacementInsightsLastPlaced> older, IReadOnlyList<PlacementInsightsLastPlaced> none,
    int most, string? closedText, string? unresolvedText, bool isExpanded, int days) : ObservableObject
{
    public string Id { get; } = id;

    public string Name { get; } = name;

    public IBrush? Brush { get; } = brush;

    public IReadOnlyList<PlacementInsightsLastPlaced> Recent { get; } = recent;

    public IReadOnlyList<PlacementInsightsLastPlaced> Older { get; } = older;

    public IReadOnlyList<PlacementInsightsLastPlaced> None { get; } = none;

    public IReadOnlyList<int> Parts { get; } = [recent.Count, older.Count, none.Count];

    /// <summary>Everyone active: the whole width of the bar, so locations can be compared.</summary>
    public int Most { get; } = most;

    public string? ClosedText { get; } = closedText;

    public bool IsClosed => ClosedText is not null;

    public bool IsOpen => ClosedText is null;

    public string? UnresolvedText { get; } = unresolvedText;

    public bool HasUnresolvedText => UnresolvedText is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    public partial bool IsExpanded { get; set; } = isExpanded;

    public string AutomationName => IsClosed
        ? $"{Name}. {ClosedText}"
        : $"{Name}: {Recent.Count} last placed in the last {days} days, {Older.Count} longer ago, {None.Count} none saved, {(IsExpanded ? "names shown" : "names hidden")}";
}
