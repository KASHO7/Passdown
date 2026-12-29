using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 44B2 (spec §24A.15): Placement's Insights — People, Locations, Matrix, Gaps and Names to check over saved placements.
/// The counting itself is tested in PlacementInsightsTests. Synthetic names only.
/// </summary>
public sealed class Phase44B2PlacementInsightsTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // Phase40DPlacementRosterTests' today
    private const string A1 = PlacementEligibility.AdmissionsOneId;

    private static AdmissionsRoster Roster()
    {
        var roster = AdmissionsRoster.Empty
            .Add("Synthetic Rivera", AdmissionsRosterGroup.SupervisorAndAbove).Add("Synthetic Kim", AdmissionsRosterGroup.TeamLead)
            .Add("Synthetic Brooks", AdmissionsRosterGroup.TeamLead).Add("Synthetic Dale", AdmissionsRosterGroup.TeamLead);
        return roster.SetActive(roster.Find("Synthetic Dale")!.Id, false);
    }

    private static PlacementDay Day(string breaker, params (string Id, string Open, string Close)[] rows) =>
        new(rows.Select(r => new PlacementAssignment(r.Id, r.Open, r.Close, false)).ToArray(), [breaker, "", "", ""]);

    private static void Seed(PlacementViewModelTests.InMemoryPlacementStore store)
    {
        store.Days[Today] = Day("", ("south-gate", "Synthetic Kim", ""));
        store.Days[Today.AddDays(-2)] = Day("Synthetic Kim", (A1, "Synthetic Rivera", "Synthetic Rivera"), ("south-gate", "Synthetic Kim", "Synthetic Dale"));
        store.Days[Today.AddDays(-9)] = Day("", ("south-gate", "Synthetic Kim/Kim", "Synthetic Kim"), ("toll-plaza", "Synthetic Kim", ""));
        store.Days[Today.AddDays(-40)] = Day("", ("south-gate", "Synthetic Rivera", ""), ("toll-plaza", "", "TBD"));
        store.Days[Today.AddDays(-300)] = Day("", (A1, "Synthetic Kim", ""), ("guest-services", "Synthetic Kim", ""));
    }

    internal static async Task<(PlacementViewModel Placement, PlacementViewModelTests.InMemoryPlacementStore Store, AdmissionsRosterState State)> InsightsAsync(
        PlacementInsightsPage page = PlacementInsightsPage.People, AdmissionsRoster? roster = null, Action<PlacementViewModelTests.InMemoryPlacementStore>? seed = null)
    {
        var (placement, store, state, _) = await Phase40DPlacementRosterTests.CreateAsync(roster ?? Roster(), seed ?? Seed);
        await placement.ShowInsightsCommand.ExecuteAsync(null);
        placement.Insights.ShowCommand.Execute(page);
        return (placement, store, state);
    }

    private static void SelectPerson(PlacementInsightsViewModel insights, string name) => insights.SelectedPerson = insights.People.Single(p => p.Name == name);

    [Fact]
    public async Task People_AreInRosterOrder_WithEveryLocation_AndZerosSaidPlainly()
    {
        var (placement, _, _) = await InsightsAsync();
        var insights = placement.Insights;

        Assert.True(placement.IsInsightsShown);
        Assert.False(placement.HasPeriodNavigation);
        Assert.Equal(
            ["Supervisor & Above", "Synthetic Rivera", "Team Lead", "Synthetic Brooks", "Synthetic Kim", "Inactive", "Synthetic Dale"],
            insights.People.Select(p => p.Name));
        SelectPerson(insights, "Synthetic Kim");
        var detail = insights.PersonDetail!;
        Assert.Equal("2 dates placed, at 2 locations · 5 assignments on those dates", detail.Summary);
        Assert.Equal(12, detail.Rows.Count); // all 11 locations and Breaker / Float
        var gate = detail.Rows.Single(r => r.Id == "south-gate");
        Assert.Equal(("2", "2", "1", "Dec 8", PlacementRecency.Recent), (gate.DatesText, gate.OpeningText, gate.ClosingText, gate.LastText, gate.Recency));
        Assert.Equal(2, gate.Bars.Sum());

        // No date in the period, and the last one of all saved dates.
        var services = detail.Rows.Single(r => r.Id == "guest-services");
        Assert.Equal(("0", PlacementRecency.Older, "Feb 13"), (services.DatesText, services.Recency, services.LastText));
        Assert.Contains("0 dates", services.AutomationName, StringComparison.Ordinal);
        Assert.Equal("None saved", detail.Rows.Single(r => r.Id == "training").LastText);

        // A Team Lead with an old Admissions One date keeps it; one without is told why there is none.
        Assert.False(detail.Rows.Single(r => r.Id == A1).HasReason);
        SelectPerson(insights, "Synthetic Brooks");
        Assert.Equal("Supervisor & Above only", insights.PersonDetail!.Rows.Single(r => r.Id == A1).Reason);
        Assert.Equal("No saved placement in this period", insights.PersonDetail.Summary);
        SelectPerson(insights, "Synthetic Dale");
        Assert.Equal("Inactive today (Team Lead)", insights.PersonDetail!.Subtitle);
        Assert.Equal("1", insights.PersonDetail.Rows.Single(r => r.Id == "south-gate").DatesText);
    }

    [Fact]
    public async Task BreakerAndFloat_AreOneNotSeparatedLine_Everywhere()
    {
        var (placement, _, _) = await InsightsAsync();
        var insights = placement.Insights;
        SelectPerson(insights, "Synthetic Kim");
        var line = Assert.Single(insights.PersonDetail!.Rows, r => r.IsBreaker);
        Assert.Equal(("Not separated", "1", "1", "–"), (line.Name, line.DatesText, line.OpeningText, line.ClosingText));
        Assert.DoesNotContain(insights.PersonDetail.Rows, r => r.Name is "Breaker" or "Float");

        insights.ShowCommand.Execute(PlacementInsightsPage.Locations);
        Assert.Equal("Not separated", insights.Locations[^1].Name);
        Assert.DoesNotContain(insights.Locations, r => r.IsItem && r.Name is "Breaker" or "Float");
        insights.SelectedLocation = insights.Locations[^1];
        Assert.Equal(("AM", "PM"), (insights.OpeningTitle, insights.ClosingTitle));
        insights.ShowCommand.Execute(PlacementInsightsPage.Matrix);
        Assert.Equal("Breaker / Float (not separated)", insights.MatrixColumns[^1].Name);
    }

    [Fact]
    public async Task Dates_OpenInDayView_AndComingBackKeepsWhatWasChosen()
    {
        var (placement, _, _) = await InsightsAsync();
        var insights = placement.Insights;
        insights.SelectedPeriod = PlacementInsightsViewModel.PeriodOptions[3];
        SelectPerson(insights, "Synthetic Kim");
        insights.SelectedPersonRow = insights.PersonDetail!.Rows.Single(r => r.Id == "toll-plaza");
        Assert.Equal("Toll Plaza (1260): 1 opening, 0 closing", insights.DatesTitle);
        var link = Assert.Single(insights.Dates);
        Assert.Equal((Today.AddDays(-9), "Tue, Dec 1", "Opening"), (link.Date, link.Text, link.Shift));

        await insights.OpenDateCommand.ExecuteAsync(link.Date);
        Assert.True(placement.IsDayMode);
        Assert.Equal(Today.AddDays(-9), placement.Date);
        Assert.Empty(insights.People); // nothing kept while another view is shown

        await placement.ShowInsightsCommand.ExecuteAsync(null);
        Assert.Equal("Synthetic Kim", insights.SelectedPerson!.Name);
        Assert.Equal("toll-plaza", insights.SelectedPersonRow!.Id);
        Assert.Equal(PlacementInsightsPeriodKind.AllSaved, insights.SelectedPeriod.Kind);
    }

    [Fact]
    public async Task MoreThanFourDates_AreShownOnRequest()
    {
        var (placement, _, _) = await InsightsAsync(seed: s =>
        {
            for (var i = 1; i <= 7; i++)
            {
                s.Days[Today.AddDays(-i)] = Day("", ("south-gate", "Synthetic Kim", ""));
            }
        });
        var insights = placement.Insights;
        SelectPerson(insights, "Synthetic Kim");
        Assert.Equal((4, "All 7 dates"), (insights.Dates.Count, insights.AllDatesText));
        Assert.Equal(Today.AddDays(-1), insights.Dates[0].Date);
        insights.ToggleAllDatesCommand.Execute(null);
        Assert.Equal((7, "Show fewer"), (insights.Dates.Count, insights.AllDatesText));
    }

    [Fact]
    public async Task Locations_ShowWhoWasPlaced_WhoWasNot_AndWhatNobodyIsCountedFor()
    {
        var (placement, _, _) = await InsightsAsync(PlacementInsightsPage.Locations);
        var insights = placement.Insights;
        insights.SelectedLocation = insights.Locations.Single(l => l.Id == "south-gate");

        var detail = insights.LocationDetail!;
        Assert.Equal(["Synthetic Dale", "Synthetic Kim", "Synthetic Rivera", "Names to check"], detail.Rows.Select(r => r.Name));
        Assert.True(detail.Rows[0].IsInactive);
        Assert.Equal("3 people placed here on 3 dates · 6 assignments", detail.Summary);
        Assert.Equal(["Synthetic Brooks"], insights.NotPlaced.Select(n => n.Name)); // active only
        Assert.Equal("Active, not placed here in this period (1)", insights.NotPlacedTitle);

        insights.SelectedLocationRow = detail.Rows[^1];
        Assert.Equal(Today.AddDays(-9), Assert.Single(insights.Dates).Date);

        insights.SelectedLocation = insights.Locations.Single(l => l.Id == A1);
        Assert.False(insights.HasNotPlaced); // a Team Lead isn't "missing" where only Supervisor & Above go
    }

    [Fact]
    public async Task AllViews_ShowTheSameNumbers()
    {
        var (placement, _, _) = await InsightsAsync();
        var insights = placement.Insights;
        SelectPerson(insights, "Synthetic Kim");
        var fromPeople = insights.PersonDetail!.Rows.ToDictionary(r => r.Id, r => r.Dates);

        insights.ShowCommand.Execute(PlacementInsightsPage.Matrix);
        var row = insights.MatrixRows.Single(r => r.Name == "Synthetic Kim");
        Assert.Equal(fromPeople, insights.MatrixColumns.Zip(row.Cells).ToDictionary(c => c.First.Place.Id, c => c.Second.Count.Dates));

        insights.ShowCommand.Execute(PlacementInsightsPage.Locations);
        foreach (var location in insights.Locations.Where(l => l.IsItem).ToArray())
        {
            insights.SelectedLocation = location;
            Assert.Equal(fromPeople[location.Id!], insights.LocationDetail!.Rows.SingleOrDefault(r => r.Name == "Synthetic Kim")?.Dates ?? 0);
        }
    }

    [Fact]
    public async Task Matrix_DescribesTheSelectedCell_AndOpensItsDatesInPeople()
    {
        var (placement, _, _) = await InsightsAsync(PlacementInsightsPage.Matrix);
        var insights = placement.Insights;
        void Cell(string person, string place)
        {
            insights.SelectedMatrixRow = insights.MatrixRows.Single(r => r.Name == person);
            insights.SelectedMatrixColumn = insights.MatrixColumns.ToList().FindIndex(c => c.Place.Id == place);
        }

        Cell("Synthetic Kim", "guest-services");
        Assert.Equal("none in this period · last Feb 13", insights.MatrixCellText);
        Assert.False(insights.CanShowMatrixDates);
        Cell("Synthetic Brooks", A1);
        Assert.Equal("Supervisor & Above only", insights.MatrixCellText);
        Cell("Synthetic Brooks", "sales");
        Assert.Equal("none saved", insights.MatrixCellText);
        Cell("Synthetic Kim", "south-gate");
        Assert.Equal(("Synthetic Kim, South Gate (1270)", "2 dates · 3 assignments (2 opening, 1 closing) · last Dec 8"), (insights.MatrixCellTitle, insights.MatrixCellText));

        insights.ShowMatrixDatesCommand.Execute(null);
        Assert.True(insights.IsPeople);
        Assert.Equal(("Synthetic Kim", "south-gate", 2), (insights.SelectedPerson!.Name, insights.SelectedPersonRow!.Id, insights.Dates.Count));
    }

    [Fact]
    public async Task Matrix_FiltersByGroupNameAndInactive()
    {
        var (placement, _, _) = await InsightsAsync(PlacementInsightsPage.Matrix);
        var insights = placement.Insights;
        string[] People() => [.. insights.MatrixRows.Where(r => r.IsPerson).Select(r => r.Name)];

        Assert.Equal(["Synthetic Rivera", "Synthetic Brooks", "Synthetic Kim", "Synthetic Dale"], People());
        insights.ShowsInactive = false;
        Assert.DoesNotContain("Synthetic Dale", People());
        insights.ShowsInactive = true;
        insights.ShowMatrixGroupCommand.Execute(AdmissionsRosterGroup.SupervisorAndAbove);
        Assert.Equal(["Synthetic Rivera"], People());
        insights.ShowMatrixGroupCommand.Execute(AdmissionsRosterGroup.TeamLead);
        Assert.Equal(["Synthetic Brooks", "Synthetic Kim", "Synthetic Dale"], People());
        insights.MatrixSearch = "nobody";
        Assert.True(insights.HasNoMatrixRows);
        Assert.Null(insights.MatrixCellText);
    }

    [Fact]
    public async Task Gaps_UseAllSavedDates_OfActivePeopleTheLocationMayTake()
    {
        var (placement, _, _) = await InsightsAsync(PlacementInsightsPage.Gaps);
        var insights = placement.Insights;
        PlacementGapRow Row(string id) => insights.GapRows.Single(r => r.Id == id);

        Assert.Equal((1, 0, 0), (Row(A1).Recent.Count, Row(A1).Older.Count, Row(A1).None.Count)); // Supervisor & Above only
        Assert.Equal(["Synthetic Kim"], Row("south-gate").Recent.Select(p => p.Name));
        Assert.Equal(["Synthetic Rivera"], Row("south-gate").Older.Select(p => p.Name));
        Assert.Equal(["Synthetic Brooks"], Row("south-gate").None.Select(p => p.Name));
        Assert.Contains("1 saved assignment here", Row("south-gate").UnresolvedText, StringComparison.Ordinal);
        Assert.Equal(["Synthetic Kim"], Row("guest-services").Older.Select(p => p.Name)); // 300 days ago, outside every period but "all"

        insights.SelectedGap = PlacementInsightsViewModel.GapOptions[2]; // 60 days
        Assert.Equal(["Synthetic Kim", "Synthetic Rivera"], Row("south-gate").Recent.Select(p => p.Name));

        insights.ToggleGapCommand.Execute(Row("toll-plaza"));
        Assert.Equal("toll-plaza", Assert.Single(insights.GapRows, r => r.IsExpanded).Id);
    }

    [Fact]
    public async Task NamesNotOnTheRoster_AreSaid_Listed_AndNeverMatched()
    {
        var (placement, store, state) = await InsightsAsync();
        var insights = placement.Insights;
        var before = store.Days.ToDictionary(d => d.Key, d => d.Value);
        Assert.Equal("2 assignments in this period with names not on the roster", insights.UnresolvedText);
        Assert.Equal("Names to check (2)", insights.NamesMenuText);

        insights.ShowCommand.Execute(PlacementInsightsPage.Names);
        Assert.Equal(["Kim", "TBD"], insights.Names.Select(n => n.Name));
        Assert.Equal("“Kim”", insights.NameDetail!.Title);
        Assert.Equal((Today.AddDays(-9), "South Gate (1270)", "Opening"), (insights.NameDetail.Rows[0].Date, insights.NameDetail.Rows[0].Place, insights.NameDetail.Rows[0].Shift));
        Assert.Equal(before, store.Days); // looking changes nothing
        Assert.Empty(store.SavedDates);

        // Once somebody is on the roster under that name, the counts follow without reloading.
        await state.ApplyAsync(AdmissionsRosterEdit.Between(state.Current, state.Current.Add("Kim", AdmissionsRosterGroup.TeamLead)));
        Assert.Equal(["TBD"], insights.Names.Select(n => n.Name));
        insights.BackCommand.Execute(null);
        Assert.True(insights.IsPeople);
        Assert.Contains(insights.People, p => p.Name == "Kim" && p.Value == "1");
    }

    [Fact]
    public async Task NothingToShow_IsSaid_NotCountedAsZero()
    {
        var (placement, _, _) = await InsightsAsync(seed: s => s.Days[Today] = Day("", ("south-gate", "Synthetic Kim", "")));
        Assert.StartsWith("No saved placements before today yet.", placement.Insights.EmptyText, StringComparison.Ordinal);
        (placement, _, _) = await InsightsAsync(roster: AdmissionsRoster.Empty);
        Assert.StartsWith("Nobody is on the Admissions Roster yet", placement.Insights.EmptyText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHiddenLocationWithHistory_IsKeptAndMarked_AndNotAGap()
    {
        var (placement, _, _) = await InsightsAsync(seed: s =>
        {
            Seed(s);
            s.Locations = [.. s.Locations.Select(l => l.Id == "toll-plaza" ? l with { IsHidden = true } : l)];
        });
        var insights = placement.Insights;
        SelectPerson(insights, "Synthetic Kim");
        Assert.Equal("Toll Plaza (1260) (hidden)", insights.PersonDetail!.Rows.Single(r => r.Id == "toll-plaza").Name);
        insights.ShowCommand.Execute(PlacementInsightsPage.Gaps);
        Assert.DoesNotContain(insights.GapRows, r => r.Id == "toll-plaza");
    }

    /// <summary>No wording that takes a plan for attendance, or a count for ability.</summary>
    [Fact]
    public async Task Wording_StaysWithPlannedPlacements()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "AGENT_BUILD_SPEC.md")))
        {
            folder = folder.Parent;
        }

        var said = File.ReadAllText(Path.Combine(folder.FullName, "src/Carowinds.Passdown.Desktop/Views/PlacementInsightsView.axaml"));
        Assert.Contains("Planned placements saved before today. Not attendance, hours, training or qualifications.", said, StringComparison.Ordinal);
        var (placement, _, _) = await InsightsAsync();
        SelectPerson(placement.Insights, "Synthetic Kim");
        var texts = placement.Insights.PersonDetail!.Rows.Select(r => r.AutomationName).Append(placement.Insights.PersonDetail.Summary);
        Assert.All(texts, t => Assert.DoesNotMatch("(?i)worked|attended|experience[^ ]|qualified|trained|best|rank|score", t.Replace("Guest Experience", "", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(1, "yesterday")]
    [InlineData(13, "13 days ago")]
    [InlineData(14, "2 weeks ago")]
    [InlineData(61, "2 months ago")]
    [InlineData(400, "13 months ago")]
    [InlineData(800, "2 years ago")]
    public void Ago_IsShort(int days, string text) => Assert.Equal(text, PlacementInsightsViewModel.Ago(Today.AddDays(-days), Today));
}
