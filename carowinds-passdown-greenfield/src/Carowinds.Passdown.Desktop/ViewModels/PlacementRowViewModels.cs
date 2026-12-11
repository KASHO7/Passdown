using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>Phase 40 (spec §24A.3): one location row in the Placement editor.</summary>
public sealed partial class PlacementRowViewModel : ObservableObject
{
    private readonly Action _changed;

    public PlacementRowViewModel(string locationId, string location, string colorHex, bool isHiddenLocation, Action changed)
    {
        LocationId = locationId;
        Location = location;
        ColorBrush = SolidColorBrush.Parse(colorHex);
        IsHiddenLocation = isHiddenLocation;
        _changed = changed;
    }

    public string LocationId { get; }

    public string Location { get; }

    /// <summary>The location's colour (the same stripe the copied picture uses).</summary>
    public IBrush ColorBrush { get; }

    /// <summary>A hidden location shown only because this date has names for it.</summary>
    public bool IsHiddenLocation { get; }

    public string OpenAutomationName => $"{Location} open";

    public string CloseAutomationName => $"{Location} close";

    public string ClosedAutomationName => $"{Location} closed";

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

    public string AutomationName => $"Breaker {Slot}";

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
