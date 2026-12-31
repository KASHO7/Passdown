using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>RC.19 Stage 5: realized geometry of the day cells and the lookup.</summary>
public partial class OperationsCalendarViewTests
{
    /// <summary>October 2026 with every kind of mark, and unpublished and unavailable days.</summary>
    private static OperationsCalendarSnapshot Stage5Month(DateOnly month, DateOnly selected)
    {
        var snapshot = FakeOperationsCalendarService.DefaultSnapshot(month, selected);
        return snapshot with
        {
            Days = snapshot.Days.Select(d => (d.Date.Day % 4) switch
            {
                0 => d with { OperatingState = OperationsCalendarOperatingState.NotPublished },
                1 => d with { OperatingState = OperationsCalendarOperatingState.Unavailable, IsMissingFinalPassdown = true },
                2 => d with { OperatingState = OperationsCalendarOperatingState.Closed, HoursChange = FakeOfficialHistoryLookup.Observed(d.Date, 14), HasAssociateDraft = true },
                _ => d with { OperatingState = OperationsCalendarOperatingState.Closed, HoursChange = FakeOfficialHistoryLookup.Observed(d.Date, 22), RelevantOperationalNoteCount = 2, ImportantOperationalNoteCount = 1 },
            }).ToList(),
        };
    }

    // The test font is wider than Segoe UI, so whether single words fit is judged on the rendered pictures, not here.
    [Theory]
    [InlineData(1920d, 1080d, false)]
    [InlineData(960d, 640d, true)]
    public async Task Stage5_EverythingInADayCell_StaysInsideIt(double width, double height, bool narrow)
    {
        var viewModel = new OperationsCalendarViewModel(new FakeOperationsCalendarService { SnapshotFactory = Stage5Month }, CreateClock());
        await viewModel.PendingLoad;
        var window = Phase35ERealize(viewModel, width, height, dark: false);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(narrow, window.GetVisualDescendants().OfType<Carowinds.Passdown.Desktop.Views.OperationsCalendarView>().Single().Classes.Contains("narrowDays"));
        foreach (var cell in window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("calendarDay")))
        {
            var bounds = Phase35EBounds(cell, window);
            foreach (var text in cell.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
            {
                var at = Phase35EBounds(text, window);
                Assert.True(at.Bottom <= bounds.Bottom + 0.5 && at.Right <= bounds.Right + 0.5, $"'{text.Text}' {at} leaves its day {bounds}.");
            }
        }

        window.Close();
    }

    [Fact]
    public async Task Stage5_Results_TakeTheMonthsPlace_AndTheMonthComesBack()
    {
        var lookup = new FakeOfficialHistoryLookup { Respond = FakeOfficialHistoryLookup.ClosedEarly };
        var viewModel = new OperationsCalendarViewModel(new FakeOperationsCalendarService(), CreateClock(), historyLookup: lookup);
        await viewModel.PendingLoad;
        var window = Phase35ERealize(viewModel, 960, 640, dark: true);
        var month = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "CalendarScroll");
        var results = window.GetVisualDescendants().OfType<Carowinds.Passdown.Desktop.Views.CalendarLookupResultsView>().Single();
        Assert.True(month.IsEffectivelyVisible && !results.IsEffectivelyVisible);

        viewModel.Lookup!.QueryText = "closed early";
        await viewModel.Lookup.PendingSearch;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(!month.IsEffectivelyVisible && results.IsEffectivelyVisible);
        var rows = results.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("resultRow")).ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.True(row.Focusable && Phase35EBounds(row, window).Right <= window.ClientSize.Width));

        viewModel.Lookup.ClearCommand.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(month.IsEffectivelyVisible && !results.IsEffectivelyVisible);
        window.Close();
    }
}
