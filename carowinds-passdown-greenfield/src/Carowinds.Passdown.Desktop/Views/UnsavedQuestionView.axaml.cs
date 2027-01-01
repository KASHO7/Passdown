using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Desktop.Views;

/// <summary>Focus only: it starts on the answer that changes nothing, and returns to where it was unless the editor has taken it.</summary>
public partial class UnsavedQuestionView : UserControl
{
    private UnsavedQuestionViewModel? _viewModel;
    private IInputElement? _focusBefore;

    public UnsavedQuestionView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as UnsavedQuestionViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(UnsavedQuestionViewModel.IsOpen) || TopLevel.GetTopLevel(this)?.FocusManager is not { } focus)
        {
            return;
        }

        if (_viewModel!.IsOpen)
        {
            _focusBefore ??= focus.GetFocusedElement();
            Dispatcher.UIThread.Post(() => KeepEditingButton.Focus(NavigationMethod.Tab), DispatcherPriority.Input);
            return;
        }

        var before = _focusBefore;
        _focusBefore = null;
        Dispatcher.UIThread.Post(
            () =>
            {
                if (_viewModel?.IsOpen != true && focus.GetFocusedElement() is not Visual { IsEffectivelyVisible: true } && before is Visual { IsEffectivelyVisible: true })
                {
                    before.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Input);
    }
}
