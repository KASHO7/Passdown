using Avalonia.Media;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>Phase 40 (spec §24A.3): one location on one date — a Day view row, or a Week view cell.</summary>
public sealed partial class PlacementRowViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly string _dateText;

    public PlacementRowViewModel(string locationId, string location, string colorHex, bool isHiddenLocation, Action changed, string dateText = "")
    {
        LocationId = locationId;
        Location = location;
        ColorBrush = SolidColorBrush.Parse(colorHex);
        IsHiddenLocation = isHiddenLocation;
        _changed = changed;
        _dateText = dateText;
    }

    public string LocationId { get; }

    public string Location { get; }

    /// <summary>The location's colour (the same stripe the copied picture uses).</summary>
    public IBrush ColorBrush { get; }

    /// <summary>A hidden location shown only because this date has names for it.</summary>
    public bool IsHiddenLocation { get; }

    public string OpenAutomationName => $"{Location} open, {_dateText}";

    public string CloseAutomationName => $"{Location} close, {_dateText}";

    public string ClosedAutomationName => $"{Location} closed, {_dateText}";

    /// <summary>Spec §24A.2: the park is open (or not yet known), the location isn't closed, and a name is missing.</summary>
    [ObservableProperty]
    public partial bool IsUnfilled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNames), nameof(IsEditable), nameof(ShowsNameFields), nameof(IsConflict), nameof(StatusText), nameof(StatusAutomationName), nameof(Category))]
    public partial string Open { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNames), nameof(IsEditable), nameof(ShowsNameFields), nameof(IsConflict), nameof(StatusText), nameof(StatusAutomationName), nameof(Category))]
    public partial string Close { get; set; } = string.Empty;

    /// <summary>The date's own Closed choice, saved with the placement (the long-standing per-date Closed tick).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable), nameof(ShowsNameFields))]
    public partial bool IsClosed { get; set; }

    /// <summary>
    /// Phase 40C (spec §24A.13): names can be typed unless the date's Closed choice is set, or a rule or exception closes
    /// the location and it has no names yet (names already there stay editable so the conflict can be resolved).
    /// </summary>
    public bool IsEditable => !IsClosed && !(State.IsAutomaticallyClosed && !HasNames);

    /// <summary>Phase 40C: a closed location with no names shows a quiet dash in the Day view instead of two disabled fields.</summary>
    public bool ShowsNameFields => IsEditable || HasNames;

    public bool HasNames => !string.IsNullOrWhiteSpace(Open) || !string.IsNullOrWhiteSpace(Close);

    /// <summary>Phase 40C: the location's status on this date (rule, exception or the date's Closed choice).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable), nameof(ShowsNameFields), nameof(IsConflict), nameof(StatusText), nameof(StatusAutomationName), nameof(Category),
        nameof(IsStatusClosed), nameof(HasDateChoice), nameof(StatusReason))]
    public partial PlacementLocationState State { get; set; } = Unset;

    private static readonly PlacementLocationState Unset = new(PlacementLocationStatus.Manual, PlacementStatusSource.Rule, string.Empty);

    /// <summary>Names on a location that a rule or exception closes on this date: shown, never removed silently.</summary>
    public bool IsConflict => State.IsAutomaticallyClosed && HasNames;

    public bool IsStatusClosed => State.IsClosed && !HasNames;

    /// <summary>The date has its own Open / Closed choice for this location (Follow its rule undoes it).</summary>
    public bool HasDateChoice => State.Source is PlacementStatusSource.DateClosed or PlacementStatusSource.DateException;

    public string StatusReason => State.Reason;

    /// <summary>Phase 40C (spec §24A.13): the status column, factual and in words.</summary>
    public string StatusText => this switch
    {
        { IsConflict: true } => $"Has names, but {Lower(State.Reason)}",
        { HasNames: true, State.IsClosed: false } => "Assigned",
        { State.Status: PlacementLocationStatus.Manual } => "—",
        _ => State.Reason,
    };

    public string StatusAutomationName => StatusText == "—" ? $"{Location}: no automatic status" : $"{Location}: {StatusText}";

    /// <summary>Phase 40C: which Day filter the row belongs to.</summary>
    public PlacementDayFilter Category => this switch
    {
        { HasNames: true, IsClosed: false } => PlacementDayFilter.Assigned,
        { State.IsClosed: true } => PlacementDayFilter.Closed,
        _ => PlacementDayFilter.Unassigned,
    };

    /// <summary>Phase 40C: the section's status commands, reachable from the row's menu (a flyout can't see the page's view model).</summary>
    public PlacementRowActions? Actions { get; init; }

    /// <summary>Phase 40C: shown under the Day view's current filter (set when the filter or date changes, not while typing).</summary>
    [ObservableProperty]
    public partial bool IsShown { get; set; } = true;

    private static string Lower(string reason) => reason.Length == 0 ? reason : char.ToLowerInvariant(reason[0]) + reason[1..];

    [ObservableProperty]
    public partial bool OpenIsDuplicate { get; set; }

    [ObservableProperty]
    public partial bool CloseIsDuplicate { get; set; }

    internal bool Suppress { get; set; }

    partial void OnOpenChanged(string value) => Notify();

    partial void OnCloseChanged(string value) => Notify();

    partial void OnIsClosedChanged(bool value) => Notify();

    private void Notify()
    {
        if (!Suppress)
        {
            _changed();
        }
    }
}

/// <summary>Phase 40C: the status commands a row's menu offers; each takes the row as its parameter.</summary>
public sealed record PlacementRowActions(
    System.Windows.Input.ICommand OpenForDate,
    System.Windows.Input.ICommand CloseForDate,
    System.Windows.Input.ICommand FollowRuleForDate,
    System.Windows.Input.ICommand StartRange,
    System.Windows.Input.ICommand ClearNames);

/// <summary>Phase 40C (spec §24A.13): the Day view's location filter.</summary>
public enum PlacementDayFilter
{
    All,
    Assigned,
    Unassigned,
    Closed,
}

/// <summary>Phase 40 (spec §24A.3): one Breaker / Float slot (AM 1, AM 2, PM 1, PM 2).</summary>
public sealed partial class PlacementBreakerViewModel(string slot, Action changed) : ObservableObject
{
    public string Slot { get; } = slot;

    public string AutomationName => $"Breaker / Float {Slot}";

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    internal bool Suppress { get; set; }

    partial void OnNameChanged(string value)
    {
        if (!Suppress)
        {
            changed();
        }
    }
}

/// <summary>Phase 40 redesign (spec §24A.2): a Week view row — one location across the seven dates' editors.</summary>
public sealed class PlacementWeekRowViewModel(string location, IBrush colorBrush, bool isHiddenLocation, IReadOnlyList<PlacementRowViewModel> cells)
{
    public string Location { get; } = location;

    public IBrush ColorBrush { get; } = colorBrush;

    public bool IsHiddenLocation { get; } = isHiddenLocation;

    public IReadOnlyList<PlacementRowViewModel> Cells { get; } = cells;
}

/// <summary>Phase 40 redesign (spec §24A.2): a Week view Breaker / Float row — one slot across the seven dates.</summary>
public sealed class PlacementWeekBreakerRowViewModel(string slot, IReadOnlyList<PlacementBreakerViewModel> cells)
{
    public string Label { get; } = $"Breaker {slot}";

    public IReadOnlyList<PlacementBreakerViewModel> Cells { get; } = cells;
}

public enum PlacementViewMode
{
    Day,
    Week,
    Overview,
}
