using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Controls;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 44B2: Placement's Insights in a real (headless) window — a large matrix realizes only the lines in view, names and
/// headings stay in place while it scrolls, cells are chosen with keyboard and mouse, and both lists keep their own
/// selection. A partial of this run-alone class. Synthetic names only; headless is not Windows evidence.
/// </summary>
public partial class Phase15ERealWindowLayoutTests
{
    private static async Task<(PlacementViewModel Placement, Window Window)> Phase44B2WindowAsync(PlacementInsightsPage page, double width, double height, int people)
    {
        var roster = new AdmissionsRoster([.. Enumerable.Range(0, people).Select(i =>
            new AdmissionsRosterMember($"p{i}", $"Synthetic Person {i:000}", i % 4 == 0 ? AdmissionsRosterGroup.SupervisorAndAbove : AdmissionsRosterGroup.TeamLead, true))]);
        var (placement, _, _) = await Phase44B2PlacementInsightsTests.InsightsAsync(page, roster, store =>
        {
            var today = new DateOnly(2026, 12, 10);
            for (var i = 1; i < 60; i++)
            {
                store.Days[today.AddDays(-i)] = new PlacementDay(
                    [.. PlacementDefaults.Locations.Select((l, n) => new PlacementAssignment(l.Id, $"Synthetic Person {(i + (n * 7)) % people:000}", "", false))], []);
            }
        });
        var window = new Window { Width = width, Height = height, Content = new PlacementView { DataContext = placement } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return (placement, window);
    }

    private static T[] Phase44B2Shown<T>(Window window)
        where T : Control => [.. window.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0)];

    [Fact]
    public async Task Phase44B2_Matrix_RealizesOnlyTheLinesInView_AndKeepsNamesAndHeadingsInPlace()
    {
        var (placement, window) = await Phase44B2WindowAsync(PlacementInsightsPage.Matrix, 760, 640, people: 300);
        try
        {
            Assert.Equal(302, placement.Insights.MatrixRows.Count);
            var lines = Phase44B2Shown<PlacementMatrixLine>(window);
            Assert.InRange(lines.Length, 8, 60);
            var header = lines.Single(l => l.IsHeader);
            var bar = Phase44B2Shown<ScrollBar>(window).Single(b => b.Name == "MatrixScroll");
            Assert.True(bar.Maximum > 0);
            Assert.True(header.ColumnWidth >= placement.Insights.MatrixColumnWidth);

            var list = Phase44B2Shown<ListBox>(window).Single(l => l.Name == "MatrixList");
            var top = header.TranslatePoint(default, window);
            list.ScrollIntoView(250);
            bar.Value = bar.Maximum;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(top, header.TranslatePoint(default, window)); // the heading doesn't scroll away
            lines = Phase44B2Shown<PlacementMatrixLine>(window);
            Assert.InRange(lines.Length, 8, 60);
            Assert.All(lines, l => Assert.Equal(bar.Maximum, l.Offset)); // cells move together; each line starts where it did
            Assert.All(lines, l => Assert.Equal(header.TranslatePoint(default, window)!.Value.X, l.TranslatePoint(default, window)!.Value.X, 1));
            Assert.Equal(-1, header.ColumnAt(PlacementMatrixLine.NameWidth - 1)); // the name covers what is under it
            Assert.Equal(placement.Insights.MatrixColumns.Count - 1, header.ColumnAt(header.Bounds.Width - 2));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public async Task Phase44B2_Matrix_CellsAreChosenWithTheKeyboard_AndScrollIntoView()
    {
        var (placement, window) = await Phase44B2WindowAsync(PlacementInsightsPage.Matrix, 760, 640, people: 42);
        try
        {
            var insights = placement.Insights;
            var list = Phase44B2Shown<ListBox>(window).Single(l => l.Name == "MatrixList");
            var bar = Phase44B2Shown<ScrollBar>(window).Single(b => b.Name == "MatrixScroll");
            void Press(Key key)
            {
                var from = (Control?)TopLevel.GetTopLevel(list)!.FocusManager!.GetFocusedElement() ?? list;
                from.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = from });
                Dispatcher.UIThread.RunJobs();
            }

            list.ContainerFromIndex(1)!.Focus(NavigationMethod.Tab);
            var first = insights.SelectedMatrixRow;
            Press(Key.Down);
            Assert.NotSame(first, insights.SelectedMatrixRow);
            for (var i = 0; i < 20; i++)
            {
                Press(Key.Right);
            }

            Assert.Equal(insights.MatrixColumns.Count - 1, insights.SelectedMatrixColumn);
            Assert.Equal(bar.Maximum, bar.Value, 1);
            Assert.Contains("Breaker / Float", insights.MatrixCellTitle, StringComparison.Ordinal);
            for (var i = 0; i < 20; i++)
            {
                Press(Key.Left);
            }

            Assert.Equal((0, 0d), (insights.SelectedMatrixColumn, bar.Value));
            Assert.False(list.ContainerFromIndex(0)!.IsEnabled); // a group heading can't be selected
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public async Task Phase44B2_PeopleAndLocations_KeepTheirOwnSelection_AndShowDates()
    {
        var (placement, window) = await Phase44B2WindowAsync(PlacementInsightsPage.People, 1072, 860, people: 14);
        try
        {
            var insights = placement.Insights;
            foreach (var page in new[] { PlacementInsightsPage.People, PlacementInsightsPage.Locations, PlacementInsightsPage.People })
            {
                insights.ShowCommand.Execute(page);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var isPeople = page == PlacementInsightsPage.People;
                Assert.NotNull(isPeople ? insights.SelectedPersonRow : insights.SelectedLocationRow);
                Assert.NotEmpty(insights.Dates);
                Assert.Contains(Phase44B2Shown<Button>(window), b => b.Command == insights.OpenDateCommand && Equals(b.Content, insights.Dates[0].Text));
                var rows = Phase44B2Shown<ListBox>(window).Single(l => l.Classes.Contains("rows"));
                Assert.Equal(isPeople ? insights.SelectedPersonRow : insights.SelectedLocationRow, rows.SelectedItem);
            }

            // Choosing another person in the list itself.
            var people = Phase44B2Shown<ListBox>(window).Single(l => l.Classes.Contains("list"));
            people.SelectedIndex = people.ItemCount - 1;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(insights.People[^1].Name, insights.PersonDetail!.Title);
            Assert.NotNull(insights.SelectedPersonRow);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Theory]
    [InlineData(752)] // the smallest window with the navigation open
    [InlineData(904)] // the smallest window
    [InlineData(1072)]
    public async Task Phase44B2_Insights_FitTheWidth(double width)
    {
        var (placement, window) = await Phase44B2WindowAsync(PlacementInsightsPage.People, width, 640, people: 14);
        try
        {
            foreach (var page in Enum.GetValues<PlacementInsightsPage>())
            {
                placement.Insights.ShowCommand.Execute(page);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.All(Phase44B2Shown<Button>(window), b => Assert.True(b.TranslatePoint(new Point(b.Bounds.Width, 0), window)!.Value.X <= width + 0.5, $"{page}: {b.Content} at {width}"));
                foreach (var last in window.GetVisualDescendants().OfType<DockPanel>().Where(p => p.Classes.Contains("cLast") && p.IsEffectivelyVisible))
                {
                    Assert.True(last.TranslatePoint(new Point(last.Bounds.Width, 0), window)!.Value.X <= width - 22, $"{page}: last placed at {width}");
                }
            }
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
