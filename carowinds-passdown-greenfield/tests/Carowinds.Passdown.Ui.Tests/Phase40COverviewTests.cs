using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 40C Milestone F (spec §24A.2, §24A.13): Overview replaces Month — Upcoming, History, search by name, location or
/// date, a read-only detail and Open placement. Synthetic names only.
/// </summary>
public sealed class Phase40COverviewTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // a Thursday
    private static readonly PlacementParkDay Closed = new(OperationsCalendarOperatingState.Closed);
    private static readonly PlacementParkDay Open = new(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM");

    private static PlacementParkDay ClosedMondays(DateOnly date) => date.DayOfWeek == DayOfWeek.Monday ? Closed : Open;

    private static async Task<(PlacementViewModel Placement, PlacementViewModelTests.InMemoryPlacementStore Store)> OverviewAsync(
        Action<PlacementViewModelTests.InMemoryPlacementStore>? seed = null)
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
                    map[d] = ClosedMondays(d);
                }

                return Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(map);
            },
            () => Today,
            delay: (_, _) => Task.CompletedTask,
            renderPng: _ => [1],
            rulesStore: new Phase40CPlacementRulesTests.InMemoryRulesStore(null));
        await placement.ActivateAsync();
        await placement.ShowOverviewCommand.ExecuteAsync(null);
        await placement.Overview.PendingRefresh;
        return (placement, store);
    }

    private static PlacementDay Day(params (string Id, string Open, string Close, bool Closed)[] rows) =>
        new(rows.Select(r => new PlacementAssignment(r.Id, r.Open, r.Close, r.Closed)).ToArray(), ["Synthetic Float", "", "", ""]);

    private static async Task SearchAsync(PlacementViewModel placement, string text)
    {
        placement.Overview.SearchText = text;
        await placement.Overview.PendingRefresh;
    }

    [Fact]
    public async Task Upcoming_ListsEveryDateOfTheMonthFromToday_WithFactualStatus()
    {
        var (placement, _) = await OverviewAsync(s =>
            s.Days[Today] = Day(("admissions-one", "Synthetic Rivera", "Synthetic Lopez", false), ("sales", "", "", true)));
        var overview = placement.Overview;

        Assert.True(placement.IsOverviewShown);
        Assert.Equal("December 2026", placement.PeriodText);
        Assert.True(overview.IsUpcoming);
        Assert.Equal(22, overview.Entries.Count); // Dec 10 – 31
        Assert.Equal("22 dates", overview.ResultText);
        var today = overview.Entries[0];
        Assert.True(today.IsToday);
        Assert.Equal("Thu, Dec 10", today.DateText);
        Assert.Equal("Placement saved · 1 assigned · 1 closed", today.StatusText);
        Assert.Equal("Not started", overview.Entries[1].StatusText);
        Assert.Equal("Park closed", overview.Entries.Single(e => e.Date == new DateOnly(2026, 12, 14)).StatusText);
        Assert.DoesNotContain(overview.Entries, e => e.StatusText.Contains("fill", StringComparison.OrdinalIgnoreCase));
        Assert.Same(today, overview.SelectedEntry);
    }

    [Fact]
    public async Task History_ListsSavedDatesBeforeToday_NewestFirst_AndAPastMonthHasNoUpcoming()
    {
        var (placement, _) = await OverviewAsync(s =>
        {
            s.Days[new DateOnly(2026, 12, 2)] = Day(("admissions-one", "Synthetic Rivera", "", false));
            s.Days[new DateOnly(2026, 12, 8)] = Day(("admissions-one", "Synthetic Kim", "", false));
            s.Days[new DateOnly(2026, 11, 20)] = Day(("admissions-one", "Synthetic Patel", "", false));
        });
        var overview = placement.Overview;

        await overview.ShowHistoryCommand.ExecuteAsync(null);

        Assert.Equal([new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 2)], overview.Entries.Select(e => e.Date));
        Assert.Equal("Placement saved · 1 assigned", overview.Entries[0].StatusText);

        await placement.PreviousCommand.ExecuteAsync(null); // November: History stays chosen
        await placement.Overview.PendingRefresh;
        Assert.True(overview.IsHistory);
        Assert.Equal([new DateOnly(2026, 11, 20)], overview.Entries.Select(e => e.Date));

        await overview.ShowUpcomingCommand.ExecuteAsync(null);
        Assert.Empty(overview.Entries);
        Assert.Equal("November 2026 is in the past. Its saved placements are under History.", overview.EmptyText);
    }

    [Fact]
    public async Task Search_FindsANameAcrossEverySavedDate_OnTheChosenSideOfToday()
    {
        var (placement, _) = await OverviewAsync(s =>
        {
            s.Days[new DateOnly(2026, 11, 20)] = Day(("admissions-one", "Synthetic Rivera", "", false));
            s.Days[new DateOnly(2026, 12, 2)] = Day(("toll-plaza", "Synthetic Kim", "Synthetic Rivera", false));
            s.Days[new DateOnly(2026, 12, 3)] = Day(("admissions-one", "Synthetic Kim", "", false));
            s.Days[new DateOnly(2027, 1, 5)] = Day(("admissions-one", "Synthetic Rivera", "", false));
        });
        var overview = placement.Overview;
        await overview.ShowHistoryCommand.ExecuteAsync(null);

        await SearchAsync(placement, "rivera");

        Assert.Equal([new DateOnly(2026, 12, 2), new DateOnly(2026, 11, 20)], overview.Entries.Select(e => e.Date));
        Assert.Equal("Synthetic Rivera — Toll Plaza (1260), Close", overview.Entries[0].MatchText);
        Assert.Equal("Searching all saved dates before today: 2 dates match", overview.ResultText);

        await overview.ShowUpcomingCommand.ExecuteAsync(null);
        Assert.Equal([new DateOnly(2027, 1, 5)], overview.Entries.Select(e => e.Date));
        Assert.Equal("Searching all saved dates from today on: 1 date matches", overview.ResultText);

        await SearchAsync(placement, "nobody");
        Assert.Empty(overview.Entries);
        Assert.Equal("No saved placement from today on matches “nobody”.", overview.EmptyText);

        overview.ClearSearchCommand.Execute(null);
        await overview.PendingRefresh;
        Assert.Equal(22, overview.Entries.Count);
        Assert.Null(overview.EmptyText);
    }

    [Fact]
    public async Task Search_FindsALocation_ABreakerAndADate()
    {
        var (placement, _) = await OverviewAsync(s =>
        {
            s.Days[new DateOnly(2026, 12, 2)] = Day(("toll-plaza", "Synthetic Kim", "", false));
            s.Days[new DateOnly(2026, 12, 3)] = Day(("admissions-one", "Synthetic Lopez", "", false));
        });
        var overview = placement.Overview;
        await overview.ShowHistoryCommand.ExecuteAsync(null);

        await SearchAsync(placement, "toll plaza");
        var hit = Assert.Single(overview.Entries);
        Assert.Equal("Toll Plaza (1260): Open Synthetic Kim", hit.MatchText);

        await SearchAsync(placement, "float");
        Assert.Equal(2, overview.Entries.Count);
        Assert.Equal("Synthetic Float — Breaker / Float AM 1", overview.Entries[0].MatchText);

        await SearchAsync(placement, "Dec 3");
        hit = Assert.Single(overview.Entries);
        Assert.Equal(new DateOnly(2026, 12, 3), hit.Date);
        Assert.Null(hit.MatchText);

        await SearchAsync(placement, "12/2/2026");
        Assert.Equal(new DateOnly(2026, 12, 2), Assert.Single(overview.Entries).Date);
    }

    [Fact]
    public async Task Detail_ShowsWhatWasPlaced_AndOpenPlacementOpensDay_WithoutSaving()
    {
        var monday = new DateOnly(2026, 12, 14);
        var (placement, store) = await OverviewAsync(s =>
            s.Days[monday] = Day(("toll-plaza", "Synthetic Kim", "", false), ("admissions-one", "Synthetic Rivera", "Synthetic Lopez", false)));
        var overview = placement.Overview;
        var before = store.Days.ToDictionary(p => p.Key, p => p.Value);

        overview.SelectedEntry = overview.Entries.Single(e => e.Date == monday);
        var detail = overview.Detail!;

        Assert.Equal("Monday, December 14, 2026", detail.DateText);
        Assert.Equal("Park closed", detail.HoursText);
        Assert.Equal(["Admissions One", "Toll Plaza (1260)"], detail.Rows.Select(r => r.Location));
        var toll = detail.Rows[1];
        Assert.True(toll.IsConflict); // names kept on a location the park closure closes
        Assert.Equal("—", toll.CloseText);
        Assert.StartsWith("Closed: ", detail.ClosedText, StringComparison.Ordinal);
        Assert.Equal("Breaker / Float: AM 1 Synthetic Float", detail.BreakersText);

        overview.SelectedEntry = overview.Entries.Single(e => e.Date == Today.AddDays(1));
        Assert.Equal("Nothing placed yet.", overview.Detail!.EmptyText);

        await overview.OpenPlacementCommand.ExecuteAsync(overview.Entries.Single(e => e.Date == monday));

        Assert.True(placement.IsDayMode);
        Assert.Equal(monday, placement.DayEditor!.Date);
        Assert.Equal(before, store.Days.ToDictionary(p => p.Key, p => p.Value));
    }
}
