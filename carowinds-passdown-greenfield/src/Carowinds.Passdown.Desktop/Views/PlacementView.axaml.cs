using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Desktop.Views;

public partial class PlacementView : UserControl
{
    private PlacementViewModel? _viewModel;
    private IInputElement? _returnFocusTo;

    public PlacementView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Phase 40 keyboard support (same as the Morning Message): opening moves focus into the dialog, closing returns focus
    /// to what opened it. Focus plumbing only — no data access here.
    /// </summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as PlacementViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlacementViewModel.IsOpen) || _viewModel is null)
        {
            return;
        }

        if (_viewModel.IsOpen)
        {
            _returnFocusTo = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(() => CopyImageButton.Focus(NavigationMethod.Tab), DispatcherPriority.Input);
        }
        else if (_returnFocusTo is { } target)
        {
            _returnFocusTo = null;
            Dispatcher.UIThread.Post(() => target.Focus(NavigationMethod.Tab), DispatcherPriority.Input);
        }
    }
}
