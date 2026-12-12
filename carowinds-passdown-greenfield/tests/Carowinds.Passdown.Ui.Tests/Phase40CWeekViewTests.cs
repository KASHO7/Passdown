using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 40C Milestone E (spec §24A.13): Week view hides confirmed closed dates with nothing placed, keeps factual
/// counts, and the copy commands follow each destination date's park operation and location rules. Synthetic names only.
/// </summary>
public sealed class Phase40CWeekViewTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // a Thursday
    private static readonly DateOnly Monday = new(2026, 12, 7);
    private static readonly PlacementParkDay Closed = new(OperationsCalendarOperatingState.Closed);
    private static readonly PlacementParkDay Open = new(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM");

    private static async Task<(PlacementViewModel Placement, PlacementViewModelTests.InMemoryPlacementStore Store)> WeekAsync(
        Func<DateOnly, PlacementParkDay> park, Action<PlacementViewModelTests.InMemoryPlacementStore>? seed = null, PlacementRuleSet? rules = null)
    {
        var store = new PlacementViewModelTests.InMemoryPlacementStore();
        seed?.Invoke(store);
        var placement = new PlacementViewModel(
            store, null, null, null,
            month =>
            {
                var map = new Dictionary<DateOnly, PlacementParkDay>();
                for (var d = month; d.Month == month.Month; d = d.AddDays(1))
                {
                    map[d] = park(d);
                }

                return Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(map);
            },
            () => Today,
            delay: (_, _) => Task.CompletedTask,
            renderPng: _ => [1],
            rulesStore: new Phase40CPlacementRulesTests.InMemoryRulesStore(rules is null ? null : new PlacementRulesLoadResult(rules, IsReadable: true, Existed: true)));
        await placement.ActivateAsync();
        await placement.ShowWeekCommand.ExecuteAsync(null);
        return (placement, store);
    }

    private static PlacementDay Names(string id, string name) => new([new PlacementAssignment(id, name, "", false)], ["", "", "", ""]);

    [Fact]
    public async Task ConfirmedClosedDatesWithNothingPlaced_AreHidden_AndCanBeShown()
    {
        var (placement, _) = await WeekAsync(d => d.DayOfWeek is DayOfWeek.Monday or DayOfWeek.Tuesday ? Closed : Open);

        Assert.Equal(5, placement.WeekColumnCount);
        Assert.Equal(Monday.AddDays(2), placement.WeekDays[0].Date);
        Assert.All(placement.WeekRows, r => Assert.Equal(5, r.Cells.Count));
        Assert.All(placement.WeekBreakerRows, r => Assert.Equal(5, r.Cells.Count));
        Assert.Equal("Park closed Mon 7, Tue 8 — hidden", placement.ClosedDaysText);
        Assert.Equal("Show closed days", placement.ClosedDaysToggleText);

        placement.ToggleClosedDaysCommand.Execute(null);

        Assert.Equal(7, placement.WeekColumnCount);
        Assert.Equal("Park closed Mon 7, Tue 8", placement.ClosedDaysText);
        Assert.Equal("Hide closed days", placement.ClosedDaysToggleText);
    }

    [Fact]
    public async Task BuyoutManualUnknownAndPlannedDates_AreNeverHidden()
    {
        var (placement, _) = await WeekAsync(
            d => d.DayOfWeek switch
            {
                DayOfWeek.Monday => Closed, // has names: shown
                DayOfWeek.Tuesday => new PlacementParkDay(OperationsCalendarOperatingState.PrivateBuyout),
                DayOfWeek.Wednesday => new PlacementParkDay(OperationsCalendarOperatingState.CustomHours, "1:00 PM – 5:00 PM"),
                DayOfWeek.Thursday => PlacementParkDay.NotChecked,
                _ => Open,
            },
            s => s.Days[Monday] = Names("admissions-one", "Synthetic Rivera"));

        Assert.Equal(7, placement.WeekColumnCount);
        Assert.Null(placement.ClosedDaysText);
        Assert.False(placement.HasClosedDays);
    }

    [Fact]
    public async Task AFullyClosedWeek_StillShowsItsDates()
    {
        var (placement, _) = await WeekAsync(_ => Closed);

        Assert.Equal(7, placement.WeekColumnCount);
        Assert.StartsWith("Park closed Mon 7", placement.ClosedDaysText, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden", placement.ClosedDaysText!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HiddenDates_StillSaveAndFlush_AndTheirCellsAreUntouched()
    {
        var (placement, store) = await WeekAsync(d => d.DayOfWeek == DayOfWeek.Monday ? Closed : Open);

        placement.WeekRows.Single(r => r.Cells[0].LocationId == "admissions-one").Cells[0].Open = "Synthetic Patel"; // Tuesday
        Assert.True(await placement.FlushAsync());

        Assert.Equal("Synthetic Patel", store.Days[Monday.AddDays(1)].For("admissions-one")!.Open);
        Assert.False(store.Days.ContainsKey(Monday));
    }

    [Fact]
    public async Task WeekCells_ForALocationItsRuleCloses_TakeNoNewNames_AndConflictsAreShown()
    {
        var (placement, _) = await WeekAsync(
            d => d.DayOfWeek == DayOfWeek.Monday ? Closed : Open,
            s => s.Days[Monday] = Names("toll-plaza", "Synthetic Brooks"));
        var toll = placement.WeekRows.Single(r => r.Cells[0].LocationId == "toll-plaza");

        Assert.True(toll.Cells[0].IsConflict); // Monday: names kept, shown as a conflict
        Assert.True(toll.Cells[0].IsEditable);

        var access = placement.WeekRows.Single(r => r.Cells[0].LocationId == "access-control");
        Assert.False(access.Cells[0].IsEditable);
        Assert.False(access.Cells[0].ShowsNameFields);
        Assert.Equal("Closed — park closed", access.Cells[0].StatusReason);
        Assert.True(access.Cells[1].IsEditable);
    }

    [Fact]
    public async Task CopyWeek_SkipsLocationsClosedOnTheDestination_AndSaysSo()
    {
        var rules = PlacementRuleSet.Defaults.WithRule("waterpark-gate",
            new PlacementLocationRule(PlacementRuleKind.Seasonal, [], [new PlacementSeason(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 13), [])]),
            DateOnly.MinValue);
        var (placement, store) = await WeekAsync(
            _ => Open,
            s =>
            {
                s.Days[Monday.AddDays(5)] = new PlacementDay(
                    [new PlacementAssignment("waterpark-gate", "Synthetic Kim", "", false), new PlacementAssignment("admissions-one", "Synthetic Rivera", "", false)],
                    ["", "", "", ""]);
                s.Days[Monday.AddDays(6)] = Names("waterpark-gate", "Synthetic Kim");
            },
            rules);

        await placement.CopyWeekToNextWeekCommand.ExecuteAsync(null);

        var saturday = store.Days[Monday.AddDays(12)];
        Assert.Equal("Synthetic Rivera", saturday.For("admissions-one")!.Open);
        Assert.Null(saturday.For("waterpark-gate"));
        Assert.False(store.Days.ContainsKey(Monday.AddDays(13))); // only Waterpark Gate: nothing left to copy
        Assert.Equal(
            "Copied 1 date into the week of December 14. Not copied: Waterpark Gate (1250) (closed for the season — last day was Dec 13).",
            placement.StatusMessage);
    }

    [Fact]
    public async Task CopyFromPrevious_SkipsClosedLocations_DropsClosedChoices_AndRefusesAParkClosedDate()
    {
        var (placement, store) = await WeekAsync(
            d => d == Today.AddDays(1) ? Closed : Open,
            s => s.Days[Today.AddDays(-1)] = new PlacementDay(
                [new PlacementAssignment("admissions-one", "Synthetic Rivera", "", false), new PlacementAssignment("sales", "", "", true)],
                ["", "", "", ""]));

        await placement.ShowDayCommand.ExecuteAsync(null); // Today
        await placement.CopyFromPreviousCommand.ExecuteAsync(null);

        var editor = placement.DayEditor!;
        Assert.Equal("Synthetic Rivera", editor.Rows.Single(r => r.LocationId == "admissions-one").Open);
        Assert.False(editor.Rows.Single(r => r.LocationId == "sales").IsClosed); // Closed choices are not copied
        Assert.Equal("Copied from Wednesday, December 9. Change what's different.", placement.StatusMessage);

        await placement.NextCommand.ExecuteAsync(null); // park closed
        await placement.CopyFromPreviousCommand.ExecuteAsync(null);

        Assert.All(placement.DayEditor!.Rows, r => Assert.False(r.HasNames));
        Assert.StartsWith("The park is closed on this date, so nothing was copied.", placement.StatusMessage, StringComparison.Ordinal);
        Assert.False(store.Days.ContainsKey(Today.AddDays(1)));
    }
}
