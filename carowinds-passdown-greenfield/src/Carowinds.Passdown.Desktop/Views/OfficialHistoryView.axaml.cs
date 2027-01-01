using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Desktop.Views;

public partial class OfficialHistoryView : UserControl
{
    public OfficialHistoryView()
    {
        InitializeComponent();
        OfficialList.Tapped += OnMonthTapped;
        OfficialList.DoubleTapped += OnMonthTapped; // a quick second click arrives only as a double tap
        OfficialList.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnMonthTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is OfficialHistoryRow { IsHeading: true } month)
        {
            Toggle(month);
            e.Handled = true;
        }
    }

    /// <summary>Enter and Space open or close the current month; Right only opens, Left only closes.</summary>
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None && OfficialList.SelectedItem is OfficialHistoryRow { Month: { } state } month
            && (e.Key is Key.Enter or Key.Space || (e.Key == Key.Right && !state.IsExpanded) || (e.Key == Key.Left && state.IsExpanded)))
        {
            Toggle(month);
            e.Handled = true;
        }
    }

    private void Toggle(OfficialHistoryRow month) => (DataContext as OfficialHistoryViewModel)?.ToggleMonthCommand.Execute(month);
}
