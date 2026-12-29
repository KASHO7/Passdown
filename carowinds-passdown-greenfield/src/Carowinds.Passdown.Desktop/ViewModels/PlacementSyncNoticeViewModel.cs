using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 43D4: one quiet line in Placement when synchronization needs the user. It never opens anything by itself. Dismissing hides the
/// line only; the conflicts stay open, and it comes back when there is something more.
/// </summary>
public sealed partial class PlacementSyncNoticeViewModel(Action review, Action resume, Action openBackups) : ObservableObject
{
    private (int Conflicts, bool MustConfirm) _now;
    private (int Conflicts, bool MustConfirm) _dismissed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown))]
    public partial string? Text { get; private set; }

    public bool IsShown => Text is not null;

    [ObservableProperty]
    public partial string ActionText { get; private set; } = "Review";

    /// <summary>Under the page title: where this page's data is.</summary>
    [ObservableProperty]
    public partial string PageNote { get; private set; } = Describe(false);

    internal void Update(PlacementSyncOverview overview)
    {
        PageNote = Describe(overview.IsEnabled);
        if (overview.Activity == PlacementSyncActivity.Synchronizing)
        {
            return; // a pass that changes nothing must not make the line blink
        }

        _now = overview.IsEnabled ? (overview.Conflicts ?? 0, overview.Activity == PlacementSyncActivity.ConfirmationRequired) : default;
        _dismissed = (Math.Min(_dismissed.Conflicts, _now.Conflicts), _dismissed.MustConfirm && _now.MustConfirm);
        Show();
    }

    private void Show()
    {
        var isConfirm = _now.MustConfirm && !_dismissed.MustConfirm;
        ActionText = isConfirm ? "Open" : "Review";
        Text = isConfirm ? "Placement synchronization waits for your confirmation."
            : _now.Conflicts > _dismissed.Conflicts ? $"{Conflicts(_now.Conflicts)} review."
            : null;
    }

    [RelayCommand]
    private void Act()
    {
        if (_now.MustConfirm && !_dismissed.MustConfirm)
        {
            resume();
        }
        else
        {
            review();
        }
    }

    [RelayCommand]
    private void Dismiss()
    {
        _dismissed = _now;
        Show();
    }

    [RelayCommand]
    private void OpenBackups() => openBackups();

    private static string Conflicts(int count) => $"{PlacementSyncPresentation.Count(count, "synchronization conflict")} {(count == 1 ? "needs" : "need")}";

    private static string Describe(bool isOn) => isOn
        ? "Plan who works each location, by day or week. Saved on this computer and shared through your Placement sync folder."
        : "Plan who works each location, by day or week. Saved on this computer.";
}
