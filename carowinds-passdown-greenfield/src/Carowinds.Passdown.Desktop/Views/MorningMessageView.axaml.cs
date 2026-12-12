using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Desktop.Views;

public partial class MorningMessageView : UserControl
{
    private MorningMessageViewModel? _viewModel;
    private IInputElement? _returnFocusTo;

    public MorningMessageView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Phase 39 keyboard support (same as View details): opening moves focus to the Copy Formatted button, closing returns
    /// focus to what opened it. Focus plumbing only — no data access here.
    /// </summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as MorningMessageViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MorningMessageViewModel.IsOpen) || _viewModel is null)
        {
            return;
        }

        if (_viewModel.IsOpen)
        {
            _returnFocusTo = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(() => CopyFormattedButton.Focus(NavigationMethod.Tab), DispatcherPriority.Input);
        }
        else if (_returnFocusTo is { } target)
        {
            _returnFocusTo = null;
            Dispatcher.UIThread.Post(() => target.Focus(NavigationMethod.Tab), DispatcherPriority.Input);
        }
    }
}
