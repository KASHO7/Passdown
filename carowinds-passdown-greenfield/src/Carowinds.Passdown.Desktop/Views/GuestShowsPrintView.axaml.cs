using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Desktop.Views;

public partial class GuestShowsPrintView : UserControl
{
    private GuestShowsPrintViewModel? _viewModel;
    private IInputElement? _returnFocusTo;

    public GuestShowsPrintView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Phase 41A keyboard support (same as the Morning Message): opening moves focus into the dialog (Close, so Escape and
    /// Tab work at once), closing returns focus to what opened it. Focus plumbing only — no data access here.
    /// </summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as GuestShowsPrintViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(GuestShowsPrintViewModel.IsOpen) || _viewModel is null)
        {
            return;
        }

        if (_viewModel.IsOpen)
        {
            _returnFocusTo = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(() => CloseButton.Focus(NavigationMethod.Tab), DispatcherPriority.Input);
        }
        else if (_returnFocusTo is { } target)
        {
            _returnFocusTo = null;
            Dispatcher.UIThread.Post(() => target.Focus(NavigationMethod.Tab), DispatcherPriority.Input);
        }
    }
}
