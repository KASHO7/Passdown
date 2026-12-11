using System.Collections.ObjectModel;
using Carowinds.Passdown.Application.Placement;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>Which roster members the panel lists.</summary>
public enum PlacementRosterPanelFilter
{
    All,
    Placed,
    Unassigned,
}

/// <summary>One member line in the roster panel: name, and where they are placed or "Unassigned".</summary>
public sealed class PlacementRosterPanelMemberViewModel(PlacementRosterMemberStatus status)
{
    public string Name { get; } = status.Member.DisplayName;

    public bool IsPlaced { get; } = status.IsPlaced;

    public bool IsPlacedTwice { get; } = status.IsPlacedTwice;

    /// <summary>"Admissions One · Open" per line, or "Unassigned".</summary>
    public string Detail { get; } = status.IsPlaced ? string.Join("\n", status.Spots.Select(s => s.ToString())) : "Unassigned";

    public string AutomationName => $"{Name}: {(IsPlaced ? string.Join(", ", status.Spots.Select(s => s.ToString())) : "unassigned")}"
        + (IsPlacedTwice ? ", placed twice on one shift" : string.Empty);
}

/// <summary>
/// Phase 40D (owner decision R9): the optional roster panel beside Day view — who on the roster is placed on the date and
/// where. Built from the date's saved-to-be placements (<see cref="PlacementRosterStatus"/>) and the roster kept in memory;
/// read-only (names are placed in the table), with a way to the roster in Settings. Never in Week view or the picture.
/// </summary>
public sealed partial class PlacementRosterPanelViewModel : ObservableObject
{
    private PlacementRosterStatusResult? _status;
    private string? _signature;

    public ObservableCollection<PlacementRosterPanelMemberViewModel> Supervisors { get; } = [];

    public ObservableCollection<PlacementRosterPanelMemberViewModel> TeamLeads { get; } = [];

    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasSupervisors { get; private set; }

    [ObservableProperty]
    public partial bool HasTeamLeads { get; private set; }

    /// <summary>The roster has no active members at all.</summary>
    [ObservableProperty]
    public partial bool IsRosterEmpty { get; private set; } = true;

    /// <summary>Members exist, but the filter shows none of them.</summary>
    [ObservableProperty]
    public partial bool IsFilteredEmpty { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll), nameof(IsFilterPlaced), nameof(IsFilterUnassigned))]
    public partial PlacementRosterPanelFilter Filter { get; private set; }

    public bool IsFilterAll => Filter == PlacementRosterPanelFilter.All;

    public bool IsFilterPlaced => Filter == PlacementRosterPanelFilter.Placed;

    public bool IsFilterUnassigned => Filter == PlacementRosterPanelFilter.Unassigned;

    /// <summary>Raised by "Edit roster in Settings…"; the section flushes and asks the shell to open Settings.</summary>
    public event EventHandler? EditRosterRequested;

    [RelayCommand]
    private void SetFilter(PlacementRosterPanelFilter filter)
    {
        Filter = filter;
        Fill();
    }

    [RelayCommand]
    private void EditRoster() => EditRosterRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Shows <paramref name="status"/>; null clears the panel.</summary>
    internal void Show(PlacementRosterStatusResult? status)
    {
        // Typing calls this on each keystroke: the lists are rebuilt only when someone's placement actually changed.
        var signature = Signature(status);
        if (signature == _signature)
        {
            return;
        }

        _signature = signature;
        _status = status;
        Summary = status?.Summary ?? string.Empty;
        IsRosterEmpty = status is null || status.ActiveCount == 0;
        Fill();
    }

    private void Fill()
    {
        bool Keep(PlacementRosterMemberStatus m) => Filter switch
        {
            PlacementRosterPanelFilter.Placed => m.IsPlaced,
            PlacementRosterPanelFilter.Unassigned => !m.IsPlaced,
            _ => true,
        };

        Replace(Supervisors, _status?.Supervisors.Where(Keep) ?? []);
        Replace(TeamLeads, _status?.TeamLeads.Where(Keep) ?? []);
        HasSupervisors = Supervisors.Count > 0;
        HasTeamLeads = TeamLeads.Count > 0;
        IsFilteredEmpty = !IsRosterEmpty && !HasSupervisors && !HasTeamLeads;
    }

    private static string? Signature(PlacementRosterStatusResult? status) => status is null
        ? null
        : string.Join("|", status.Supervisors.Concat(status.TeamLeads)
            .Select(m => m.Member.Id + ":" + m.Member.DisplayName + ":" + string.Join(";", m.Spots.Select(s => s.ToString()))));

    private static void Replace(ObservableCollection<PlacementRosterPanelMemberViewModel> target, IEnumerable<PlacementRosterMemberStatus> members)
    {
        target.Clear();
        foreach (var member in members)
        {
            target.Add(new PlacementRosterPanelMemberViewModel(member));
        }
    }
}
