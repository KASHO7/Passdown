using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Desktop.Views;

/// <summary>
/// Phase 40 (spec §24A.2): the Admissions Placement section. Code-behind is presentation only: since Phase 40C it keeps
/// Week view's pinned location column and date headers scrolled with the grid, and sizes the grid's columns (shared
/// width, never narrower than <see cref="PlacementViewModel.WeekMinColumnWidth"/>).
/// </summary>
public partial class PlacementView : UserControl
{
    private const double ScrollBarAllowance = 26;

    private PlacementViewModel? _viewModel;
    private bool _syncing;

    public PlacementView()
    {
        InitializeComponent();
        WeekBodyScroll.ScrollChanged += (_, _) => SyncFromBody();
        WeekLocationScroll.ScrollChanged += (_, _) => SyncFromLocations();
        WeekBodyScroll.SizeChanged += (_, _) => SizeWeekColumns();
    }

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

        SizeWeekColumns();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlacementViewModel.WeekColumnCount) or nameof(PlacementViewModel.IsWeekEditing))
        {
            SizeWeekColumns();
        }
    }

    private void SizeWeekColumns()
    {
        var columns = Math.Max(1, _viewModel?.WeekColumnCount ?? 7);
        // The body's own width less room for its vertical scroll bar (the viewport is not reliable before layout settles).
        var available = WeekBodyScroll.Bounds.Width - ScrollBarAllowance;
        if (available <= 0)
        {
            return;
        }

        var width = Math.Floor(Math.Max(available, columns * PlacementViewModel.WeekMinColumnWidth));
        if (double.IsNaN(WeekBodyContent.Width) || Math.Abs(WeekBodyContent.Width - width) >= 1)
        {
            WeekBodyContent.Width = width;
            WeekHeaderContent.Width = width;
        }
    }

    private void SyncFromBody()
    {
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        WeekHeaderScroll.Offset = new Vector(WeekBodyScroll.Offset.X, 0);
        WeekLocationScroll.Offset = new Vector(0, WeekBodyScroll.Offset.Y);
        _syncing = false;
    }

    private void SyncFromLocations()
    {
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        WeekBodyScroll.Offset = new Vector(WeekBodyScroll.Offset.X, WeekLocationScroll.Offset.Y);
        _syncing = false;
    }
}
