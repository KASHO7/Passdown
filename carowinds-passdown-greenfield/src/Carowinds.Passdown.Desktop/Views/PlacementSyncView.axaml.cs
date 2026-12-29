using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Desktop.Views;

/// <summary>Phase 43D3: see the markup. Presentation only: keeps the keyboard focus on what was just shown.</summary>
public partial class PlacementSyncView : UserControl
{
    private PlacementSyncViewModel? _viewModel;

    public PlacementSyncView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _viewModel?.PropertyChanged -= OnViewModelChanged;
        _viewModel = DataContext as PlacementSyncViewModel;
        _viewModel?.PropertyChanged += OnViewModelChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlacementSyncViewModel.Stage) or nameof(PlacementSyncViewModel.IsConfirmingRestore) or nameof(PlacementSyncViewModel.IsCombining))
        {
            // The focused button may just have gone; the heading or the safe answer takes the focus, so the next Tab starts there.
            Dispatcher.UIThread.Post(MoveFocus, DispatcherPriority.Loaded);
        }
    }

    private void MoveFocus()
    {
        if (_viewModel is null or { IsWorking: true })
        {
            return;
        }

        if (_viewModel.IsConfirmingRestore)
        {
            KeepButton.Focus();
        }
        else if (_viewModel.IsCombining)
        {
            CombineScroll.Offset = default;
            CombineTitle.Focus();
        }
        else if (_viewModel.IsReview)
        {
            ReviewPane.FocusList();
        }
        else
        {
            PageScroll.Offset = default;
            PageTitle.Focus();
        }
    }
}
