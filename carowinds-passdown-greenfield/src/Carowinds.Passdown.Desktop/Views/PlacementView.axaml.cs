using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Desktop.Views;

/// <summary>
/// Phase 40 (spec §24A.2): the Admissions Placement section. Code-behind is presentation and focus only: since Phase 40C it keeps
/// Week view's pinned location column and date headers scrolled with the grid, and sizes the grid's columns (shared
/// width, never narrower than <see cref="PlacementViewModel.WeekMinColumnWidth"/>); since Phase 40D it places the Day
/// roster panel beside or over the table.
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
        DayLayout.SizeChanged += (_, _) => PlaceRosterPanel();
        SizeChanged += (_, e) => Classes.Set("noSearchRoom", e.NewSize.Width < 860); // Phase 44B2: Insights' own search
        // Phase 40D: leaving a name field is the moment an entry is checked (never while typing).
        AddHandler(GotFocusEvent, OnNameFieldGotFocus, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, OnNameFieldLostFocus, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private static AutoCompleteBox? NameFieldOf(Avalonia.Interactivity.RoutedEventArgs e) =>
        e.Source as AutoCompleteBox ?? (e.Source as Control)?.FindAncestorOfType<AutoCompleteBox>();

    /// <summary>Phase 43D4: tells the view model which name field has the focus, so a received change never touches it.</summary>
    private void OnNameFieldGotFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (NameFieldOf(e) is { DataContext: PlacementRowViewModel or PlacementBreakerViewModel } field)
        {
            _viewModel?.BeginEntry(field.DataContext, Equals(field.Tag, "Open"));
        }
    }

    private void OnNameFieldLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (NameFieldOf(e) is not { } field || field.IsKeyboardFocusWithin)
        {
            return;
        }

        // Phase 43D4: the focus went into this field's own suggestion list, so a name is being picked: the entry isn't over.
        if (IsInOwnList(field))
        {
            return;
        }

        if (field.DataContext is PlacementRowViewModel row)
        {
            if (Equals(field.Tag, "Open"))
            {
                row.CommitOpen();
            }
            else if (Equals(field.Tag, "Close"))
            {
                row.CommitClose();
            }
        }

        _viewModel?.EndEntry(field.DataContext, Equals(field.Tag, "Open"));
    }

    /// <summary>The focus is in this field's own suggestion list (a name is being clicked there); the list may already be closing.</summary>
    private static bool IsInOwnList(AutoCompleteBox field) =>
        TopLevel.GetTopLevel(field)?.FocusManager?.GetFocusedElement() is Control focused
        && (focused as ListBox ?? focused.FindAncestorOfType<ListBox>())?.TemplatedParent == field;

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
        PlaceRosterPanel();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlacementViewModel.WeekColumnCount) or nameof(PlacementViewModel.IsWeekEditing))
        {
            SizeWeekColumns();
        }
    }

    /// <summary>
    /// Phase 40D: the roster panel sits beside the Day table, or — when the section is narrower than
    /// <see cref="PlacementViewModel.RosterPanelOverlayBelow"/> — over the table's right edge, so the table is never squeezed.
    /// Layout only.
    /// </summary>
    private void PlaceRosterPanel()
    {
        var width = DayLayout.Bounds.Width;
        var overlay = width > 0 && width < PlacementViewModel.RosterPanelOverlayBelow;
        _viewModel?.SetRosterPanelOverlay(overlay);
        // RC.19 Stage 7: beside the table the panel takes the room the table leaves, up to a readable width.
        RosterPanelHost.Width = overlay ? PlacementViewModel.RosterPanelWidth
            : Math.Clamp(width - PlacementViewModel.DayTableMaxWidth - 12, PlacementViewModel.RosterPanelWidth, PlacementViewModel.RosterPanelMaxWidth);
        RosterPanelHost.Classes.Set("stacked", RosterPanelHost.Width < 380);
        if (RosterPanelHost.Classes.Contains("overlay") == overlay && Grid.GetColumn(RosterPanelHost) == (overlay ? 0 : 1))
        {
            return;
        }

        RosterPanelHost.Classes.Set("overlay", overlay);
        Grid.SetColumn(RosterPanelHost, overlay ? 0 : 1);
        Grid.SetColumnSpan(RosterPanelHost, overlay ? 2 : 1);
        RosterPanelHost.Margin = overlay ? new Thickness(0) : new Thickness(12, 0, 0, 0);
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
