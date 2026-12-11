using Avalonia.Media;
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
    public partial string Open { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Close { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    public partial bool IsClosed { get; set; }

    public bool IsEditable => !IsClosed;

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

/// <summary>Phase 40 (spec §24A.4): one location in Edit locations.</summary>
public sealed partial class PlacementLocationEditorViewModel(string id, string name, bool isHidden) : ObservableObject
{
    public string Id { get; } = id;

    /// <summary>The name before editing, restored if the field is left blank.</summary>
    public string OriginalName { get; } = name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    public partial string Name { get; set; } = name;

    [ObservableProperty]
    public partial bool IsHidden { get; set; } = isHidden;

    public string AutomationName => $"Location name {Name}";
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

/// <summary>Phase 40 redesign (spec §24A.2): one Month view date — its hours and how complete its placement is.</summary>
public sealed class PlacementMonthDayViewModel(DateOnly date, bool isInMonth, bool isToday, PlacementHours hours, string statusText, PlacementMonthStatus status)
{
    public DateOnly Date { get; } = date;

    public string DayNumber { get; } = date.Day.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public bool IsInMonth { get; } = isInMonth;

    public bool IsToday { get; } = isToday;

    public string HoursText { get; } = hours.ShortText;

    public bool IsParkClosed { get; } = hours.IsClosed;

    public string StatusText { get; } = statusText;

    public bool IsComplete { get; } = status == PlacementMonthStatus.Complete;

    public bool IsPartial { get; } = status == PlacementMonthStatus.Partial;

    public bool IsNotStarted { get; } = status == PlacementMonthStatus.NotStarted;

    public string AutomationName { get; } =
        $"{date.ToString("dddd, MMMM d", System.Globalization.CultureInfo.GetCultureInfo("en-US"))}, {hours.ShortText}, {statusText}. Open this week";
}

public enum PlacementMonthStatus
{
    None,
    NotStarted,
    Partial,
    Complete,
}

public enum PlacementViewMode
{
    Day,
    Week,
    Month,
}
