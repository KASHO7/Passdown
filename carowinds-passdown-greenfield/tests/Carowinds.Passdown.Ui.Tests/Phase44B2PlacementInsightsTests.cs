using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 44B2 (spec §24A.15): Placement's Insights — People, Locations and Names to check over saved placements, as redrawn in RC.19 Stage 7.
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
        Assert.Equal([2, 2, 2, 2], gate.Counts.Select(c => c.Dates));
        Assert.Equal(("2 opening, 1 closing", "Dec 8"), (gate.SplitText, gate.LastText));
        Assert.Equal(1, gate.Share); // the most of any line

        // No date in the period, and the last one of all saved dates.
        var services = detail.Rows.Single(r => r.Id == "guest-services");
        Assert.Equal([0, 0, 1, 1], services.Counts.Select(c => c.Dates));
        Assert.Equal("Feb 13", services.LastText);
        Assert.Contains("0 dates", services.AutomationName, StringComparison.Ordinal);
        Assert.Equal("Never saved", detail.Rows.Single(r => r.Id == "training").LastText);

        // A Team Lead with an old Admissions One date keeps it; one without is told why there is none.
        Assert.False(detail.Rows.Single(r => r.Id == A1).HasReason);
        SelectPerson(insights, "Synthetic Brooks");
        Assert.Equal("Supervisor & Above only", insights.PersonDetail!.Rows.Single(r => r.Id == A1).Reason);
        Assert.Equal("No saved placement in this period", insights.PersonDetail.Summary);
        SelectPerson(insights, "Synthetic Dale");
        Assert.Equal("Inactive today (Team Lead)", insights.PersonDetail!.Subtitle);
        Assert.Equal(1, insights.PersonDetail.Rows.Single(r => r.Id == "south-gate").Dates);
    }

    [Fact]
    public async Task BreakerAndFloat_AreOneLine_Everywhere()
    {
        var (placement, _, _) = await InsightsAsync();
        var insights = placement.Insights;
        SelectPerson(insights, "Synthetic Kim");
        var line = Assert.Single(insights.PersonDetail!.Rows, r => r.Id == PlacementInsightsPlace.BreakerFloatId);
        Assert.Equal(("Breaker and Float", 1, "1 AM, 0 PM"), (line.Name, line.Dates, line.SplitText));
        Assert.DoesNotContain(insights.PersonDetail.Rows, r => r.Name is "Breaker" or "Float");

        insights.ShowCommand.Execute(PlacementInsightsPage.Locations);
        Assert.Equal("Breaker and Float", insights.Locations[^1].Name);
        Assert.DoesNotContain(insights.Locations, r => r.IsItem && r.Name is "Breaker" or "Float");
        insights.SelectedLocation = insights.Locations[^1];
        Assert.Equal("Breaker and Float (not separated)", insights.LocationDetail!.Title);
        Assert.Equal("1 AM, 0 PM", insights.LocationDetail.Rows.Single(r => r.Name == "Synthetic Kim").SplitText);
    }

    [Fact]
    public async Task Dates_OpenInDayView_AndComingBackKeepsWhatWasChosen()
    {
        var (placement, _, _) = await InsightsAsync();
        var insights = placement.Insights;
        insights.SelectedPeriod = PlacementInsightsViewModel.PeriodOptions[3];
        SelectPerson(insights, "Synthetic Kim");
        insights.SelectedPersonRow = insights.PersonDetail!.Rows.Single(r => r.Id == "toll-plaza");
        Assert.Equal("Toll Plaza (1260), all saved dates: 1 opening, 0 closing", insights.DatesTitle);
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
        // Active people, never first and then longest ago; inactive people with dates here after them; then what counts for nobody.
        Assert.Equal(["Synthetic Brooks", "Synthetic Rivera", "Synthetic Kim", "Synthetic Dale", "Names to check"], detail.Rows.Select(r => r.Name));
        Assert.Equal(["Never saved", "Oct 31", "Dec 8", "Dec 8", "Dec 1"], detail.Rows.Select(r => r.LastText));
        Assert.True(detail.Rows[3].IsInactive);
        Assert.Equal("3 people placed here on 3 dates · 6 assignments", detail.Summary);
        var summary = insights.SelectedLocation!;
        Assert.Equal(("Synthetic Kim", "2 of 3", "2 of 3"), (summary.MostText, summary.MostCountText, summary.UsedText)); // active people: Kim, Rivera of three

        insights.SelectedLocationRow = detail.Rows[^1];
        Assert.Equal(Today.AddDays(-9), Assert.Single(insights.Dates).Date);

        insights.SelectedLocation = insights.Locations.Single(l => l.Id == A1);
        Assert.Equal(["Synthetic Rivera", "Synthetic Kim"], insights.LocationDetail!.Rows.Select(r => r.Name).OrderByDescending(n => n)); // Kim only for an earlier date; Brooks may not
        Assert.Equal("Supervisor & Above only", insights.LocationDetail.Subtitle);
    }

    [Fact]
    public async Task AllViews_ShowTheSameNumbers()
    {
        var (placement, _, _) = await InsightsAsync();
        var insights = placement.Insights;
        SelectPerson(insights, "Synthetic Kim");
        var fromPeople = insights.PersonDetail!.Rows.ToDictionary(r => r.Id, r => r.Dates);

        insights.ShowCommand.Execute(PlacementInsightsPage.Locations);
        foreach (var location in insights.Locations.Where(l => l.IsItem).ToArray())
        {
            insights.SelectedLocation = location;
            Assert.Equal(fromPeople[location.Id!], insights.LocationDetail!.Rows.SingleOrDefault(r => r.Name == "Synthetic Kim")?.Dates ?? 0);
        }
    }

    /// <summary>Every number on screen against the unchanged calculation, for each person, location and period.</summary>
    [Fact]
    public async Task EveryNumberShown_IsTheCalculations_InAllFourPeriods()
    {
        var random = new Random(19);
        var roster = Roster();
        string[] texts = ["", "Synthetic Kim", "Synthetic Rivera", "Synthetic Dale", "Synthetic Brooks/Synthetic Kim", "TBD"];
        string Text() => texts[random.Next(texts.Length)];
        IReadOnlyDictionary<DateOnly, PlacementDay> saved = Enumerable.Range(-2, 500).Where(_ => random.Next(4) > 0).ToDictionary(d => Today.AddDays(-d), _ =>
            new PlacementDay([.. PlacementDefaults.Locations.Select(l => new PlacementAssignment(l.Id, Text(), Text(), random.Next(8) == 0))], [Text(), Text(), Text(), Text()]));
        var data = PlacementInsights.Create(saved, roster, PlacementDefaults.Locations, PlacementRuleSet.Empty, Today);
        var insights = new PlacementInsightsViewModel(_ => Task.CompletedTask, () => Today);
        insights.Load(saved, PlacementDefaults.Locations, PlacementRuleSet.Empty, roster, true);
        int[] Expected(string? person, string? place) => [.. PlacementInsightsViewModel.PeriodOptions.Select(o => data.Count(person, place, data.Period(o.Kind)).Dates)];
        int[] Shown(PlacementInsightsCounted line) => [.. line.Counts.Select(c => c.Dates)];

        foreach (var option in PlacementInsightsViewModel.PeriodOptions)
        {
            insights.ShowPeriodCommand.Execute(option.Kind);
            insights.ShowCommand.Execute(PlacementInsightsPage.People);
            foreach (var person in insights.People.Where(p => p.IsItem).ToArray())
            {
                insights.SelectedPerson = person;
                Assert.Equal(Expected(person.Id, null), Shown(person));
                Assert.All(insights.PersonDetail!.Rows.Where(r => r.HasCounts), r => Assert.Equal(Expected(person.Id, r.Id), Shown(r)));
                Assert.Equal(data.Count(person.Id, null, data.Period(option.Kind)).Dates, person.Dates);
                Assert.Equal(Expected(person.Id, null)[2], insights.PersonDetail.Months.Where(m => m.IsPast).Sum(m => int.Parse(m.CountText, System.Globalization.CultureInfo.InvariantCulture)));
                Assert.Equal(insights.PersonDetail.Rows.Max(r => r.Dates), insights.PersonDetail.Rows.Single(r => r.FullName.StartsWith(person.MostText, StringComparison.Ordinal)).Dates);
            }

            insights.ShowCommand.Execute(PlacementInsightsPage.Locations);
            foreach (var place in insights.Locations.ToArray())
            {
                insights.SelectedLocation = place;
                Assert.Equal(Expected(null, place.Id), Shown(place));
                Assert.All(insights.LocationDetail!.Rows.Where(r => !r.IsUnresolved), r => Assert.Equal(Expected(r.Id, place.Id), Shown(r)));
            }
        }
    }

    [Fact]
    public async Task ThisYear_IsAlwaysInTheDetails_ByMonth_AndMonthsBeforeTheFirstSavedDateAreNotZero()
    {
        var (placement, _, _) = await InsightsAsync();
        var insights = placement.Insights;
        insights.ShowPeriodCommand.Execute(PlacementInsightsPeriodKind.Last30Days);
        SelectPerson(insights, "Synthetic Kim");
        var detail = insights.PersonDetail!;
        Assert.Equal(("3", "dates", "Feb 13 – Dec 9, from the first saved date"), (detail.YearText, detail.YearUnit, detail.YearSpan));
        Assert.Equal(["", "1", "0", "0", "0", "0", "0", "0", "0", "0", "0", "2"], detail.Months.Select(m => m.CountText));
        Assert.False(detail.Months[0].IsPast);
        Assert.True(insights.IsLast30Days);
        Assert.Equal("Most often, last 30 days", insights.MostTitle);
    }

    [Fact]
    public async Task Search_FindsPeopleAndLocations_AndSaysTheChosenPeriod()
    {
        var (placement, _, _) = await InsightsAsync();
        var insights = placement.Insights;
        insights.SearchText = "kim";
        Assert.Equal(["Team Lead", "Synthetic Kim"], insights.People.Select(p => p.Name));
        Assert.Contains("2 dates in the last 30 days, 2 in the last 90 days, 3 this year, 3 in all saved dates", insights.People[1].AutomationName, StringComparison.Ordinal);
        insights.ShowCommand.Execute(PlacementInsightsPage.Locations);
        insights.SearchText = "gate";
        Assert.Equal(["Waterpark Gate (1250)", "South Gate (1270)"], insights.Locations.Select(l => l.Name));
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
        Assert.Equal("Feb 13 – Dec 9 · 4 dates with a placement", insights.PeriodText); // all saved dates, whatever period was chosen
        Assert.Equal("“Kim”", insights.NameDetail!.Title);
        Assert.Equal((Today.AddDays(-9), "South Gate (1270)", "Opening"), (insights.NameDetail.Rows[0].Date, insights.NameDetail.Rows[0].Place, insights.NameDetail.Rows[0].Shift));
        Assert.Equal(before, store.Days); // looking changes nothing
        Assert.Empty(store.SavedDates);

        // Once somebody is on the roster under that name, the counts follow without reloading.
        await state.ApplyAsync(AdmissionsRosterEdit.Between(state.Current, state.Current.Add("Kim", AdmissionsRosterGroup.TeamLead)));
        Assert.Equal(["TBD"], insights.Names.Select(n => n.Name));
        insights.BackCommand.Execute(null);
        Assert.True(insights.IsPeople);
        Assert.Contains(insights.People, p => p.Name == "Kim" && p.Dates == 1);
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
    public async Task AHiddenLocationWithHistory_IsKeptAndMarked()
    {
        var (placement, _, _) = await InsightsAsync(seed: s =>
        {
            Seed(s);
            s.Locations = [.. s.Locations.Select(l => l.Id == "toll-plaza" ? l with { IsHidden = true } : l)];
        });
        var insights = placement.Insights;
        SelectPerson(insights, "Synthetic Kim");
        Assert.Equal("Toll Plaza (1260) (hidden)", insights.PersonDetail!.Rows.Single(r => r.Id == "toll-plaza").Name);
        insights.ShowCommand.Execute(PlacementInsightsPage.Locations);
        insights.SelectedLocation = insights.Locations.Single(l => l.Name == "Toll Plaza (1260) (hidden)");
        Assert.Equal(1, insights.LocationDetail!.Rows.Single(r => r.Name == "Synthetic Kim").Dates);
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
