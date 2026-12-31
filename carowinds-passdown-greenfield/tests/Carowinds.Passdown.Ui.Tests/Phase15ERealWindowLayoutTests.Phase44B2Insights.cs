using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 44B2: Placement's Insights in a real (headless) window — a large roster realizes only the lines in view, headings
/// stand over their columns, nothing is cut at the smallest window, and both lists keep their own selection. A partial of this run-alone class. Synthetic names only; headless is not Windows evidence.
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
    public async Task Rc19_Insights_ALargeRoster_RealizesOnlyTheLinesInView_AndHeadingsCantBeChosen()
    {
        var (placement, window) = await Phase44B2WindowAsync(PlacementInsightsPage.People, 1660, 860, people: 300);
        try
        {
            Assert.Equal(302, placement.Insights.People.Count);
            var list = Phase44B2Shown<ListBox>(window).Single(l => l.Classes.Contains("summary"));
            Assert.InRange(list.GetRealizedContainers().Count(), 8, 60);
            Assert.False(list.ContainerFromIndex(0)!.IsEnabled);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Theory]
    [InlineData(1712, 4, true)] // 1920 wide, navigation open
    [InlineData(1158, 4, false)] // 1366 wide
    [InlineData(904, 1, false)] // the smallest window
    [InlineData(752, 1, false)] // the smallest window with the navigation open
    public async Task Rc19_Insights_HeadingsStandOverTheirColumns_NamesFit_AndTheChosenPeriodAlwaysShows(double width, int periods, bool showsMost)
    {
        var (placement, window) = await Phase44B2WindowAsync(PlacementInsightsPage.People, width, 860, people: 14);
        try
        {
            var insights = placement.Insights;
            foreach (var kind in Enum.GetValues<PlacementInsightsPeriodKind>())
            {
                insights.ShowPeriodCommand.Execute(kind);
                foreach (var page in new[] { PlacementInsightsPage.People, PlacementInsightsPage.Locations })
                {
                    insights.ShowCommand.Execute(page);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    double Right(Visual v) => v.TranslatePoint(new Point(v.Bounds.Width, 0), window)!.Value.X;
                    foreach (var (card, expected) in new[] { ("overview", periods), ("detail", width < 800 ? kind == PlacementInsightsPeriodKind.ThisYear ? 1 : 2 : 4) })
                    {
                        var counts = Phase44B2Shown<TextBlock>(window).Where(b => b.Classes.Contains("count") && b.GetVisualAncestors().OfType<Border>().Any(a => a.Classes.Contains(card))).ToArray();
                        var headings = counts.Where(b => b.Classes.Contains("columnHeader")).ToArray();
                        Assert.Equal(expected, headings.Length);
                        Assert.Single(headings, h => h.Classes.Contains("current"));
                        Assert.Equal(headings.Select(h => Math.Round(Right(h))).Order(), counts.Except(headings).Select(c => Math.Round(Right(c))).Distinct().Order());
                    }

                    Assert.Equal(showsMost, Phase44B2Shown<TextBlock>(window).Any(b => b.Text == insights.MostTitle));
                    if (width != 752)
                    {
                        // The longest standard location, bold, takes 163 in the application's font (the headless font is wider, so its own width says nothing).
                        Assert.All(Phase44B2Shown<TextBlock>(window).Where(b => b.Classes.Contains("itemName") && !((b.DataContext as PlacementInsightsRow)?.HasReason ?? false)), b => Assert.True(b.Bounds.Width >= 164, $"{page} {width}: {b.Text} has {b.Bounds.Width}"));
                    }

                    Assert.All(Phase44B2Shown<ScrollViewer>(window).Where(s => s.Parent is Border b && b.Classes.Contains("detail")), s => Assert.Equal(0, s.Offset.Y)); // who it is comes first
                }
            }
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
            var people = Phase44B2Shown<ListBox>(window).Single(l => l.Classes.Contains("summary"));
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
                foreach (var last in window.GetVisualDescendants().OfType<Panel>().Where(p => p.Classes.Contains("cLast") && p.IsEffectivelyVisible))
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
