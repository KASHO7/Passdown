using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Carowinds.Passdown.Desktop.Controls;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Desktop.Views;

/// <summary>
/// Phase 44B2 (spec §24A.15): Placement's Insights. Layout and input only: the narrow layout, and choosing a matrix cell with the
/// mouse or the keyboard while names and headings stay in place.
/// </summary>
public partial class PlacementInsightsView : UserControl
{
    internal const double NarrowBelow = 900;

    private PlacementInsightsViewModel? _viewModel;

    public PlacementInsightsView()
    {
        InitializeComponent();
        Tag = 2;
        SizeChanged += (_, e) => Fit(e.NewSize.Width);
        MatrixList.SizeChanged += (_, _) => SizeMatrix();
        MatrixList.AddHandler(PointerPressedEvent, OnMatrixPressed, RoutingStrategies.Tunnel);
        MatrixList.AddHandler(KeyDownEvent, OnMatrixKeyDown, RoutingStrategies.Tunnel);
        MatrixList.AddHandler(PointerWheelChangedEvent, OnMatrixWheel, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as PlacementInsightsViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlacementInsightsViewModel.MatrixColumns) or nameof(PlacementInsightsViewModel.MatrixColumnWidth))
        {
            SizeMatrix();
        }
    }

    private void Fit(double width)
    {
        var narrow = width < NarrowBelow;
        Classes.Set("narrow", narrow);
        Tag = narrow ? 1 : 2; // columns of the "not placed here" list
        PeopleCard.Width = narrow ? 182 : 204;
        LocationsCard.Width = narrow ? 222 : 236;
    }

    // ----- Matrix -----

    private void SizeMatrix()
    {
        if (_viewModel is null || MatrixList.Bounds.Width <= 0)
        {
            return;
        }

        var view = Math.Max(0, MatrixList.Bounds.Width - PlacementMatrixLine.NameWidth);
        var columns = Math.Max(1, _viewModel.MatrixColumns.Count);
        var width = Math.Max(_viewModel.MatrixColumnWidth, Math.Floor(view / columns)); // fills a wide window
        MatrixHeader.ColumnWidth = width;
        MatrixScroll.ViewportSize = view;
        MatrixScroll.LargeChange = view;
        MatrixScroll.SmallChange = width;
        MatrixScroll.Maximum = Math.Max(0, (columns * width) - view);
        MatrixScroll.Value = Math.Min(MatrixScroll.Value, MatrixScroll.Maximum);
    }

    private void OnMatrixPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<PlacementMatrixLine>(includeSelf: true) is { Row.IsPerson: true } line
            && line.ColumnAt(e.GetPosition(line).X) is >= 0 and var column && _viewModel is not null)
        {
            _viewModel.SelectedMatrixColumn = column; // the list itself selects the line
        }
    }

    private void OnMatrixKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null || e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right))
        {
            return;
        }

        var column = Math.Clamp(_viewModel.SelectedMatrixColumn + (e.Key == Key.Right ? 1 : -1), 0, Math.Max(0, _viewModel.MatrixColumns.Count - 1));
        _viewModel.SelectedMatrixColumn = column;
        var left = column * MatrixHeader.ColumnWidth;
        var right = left + MatrixHeader.ColumnWidth - MatrixScroll.ViewportSize;
        MatrixScroll.Value = Math.Clamp(MatrixScroll.Value, Math.Min(Math.Max(0, right), MatrixScroll.Maximum), Math.Min(left, MatrixScroll.Maximum));
        e.Handled = true;
    }

    /// <summary>Sideways: a trackpad's sideways movement, or the wheel with Shift.</summary>
    private void OnMatrixWheel(object? sender, PointerWheelEventArgs e)
    {
        var sideways = e.Delta.X != 0 ? e.Delta.X : e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? e.Delta.Y : 0;
        if (sideways != 0 && Math.Abs(sideways) >= (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0 : Math.Abs(e.Delta.Y)))
        {
            MatrixScroll.Value = Math.Clamp(MatrixScroll.Value - (sideways * 50), 0, MatrixScroll.Maximum);
            e.Handled = true;
        }
    }
}
