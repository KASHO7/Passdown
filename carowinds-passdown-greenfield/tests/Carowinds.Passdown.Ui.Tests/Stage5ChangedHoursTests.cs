using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.HoursHistory;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>RC.19 Stage 5: the words for changed hours, the Calendar's day marks and panel, and the lookup.</summary>
public class Stage5ChangedHoursTests
{
    private static readonly DateOnly Day = new(2026, 10, 10);

    private static ParkHoursChange Known(int month, int day) => FakeOfficialHistoryLookup.ThreeDates.Single(c => c.Date == new DateOnly(2026, month, day));

    // ------------------------------------------------------------------ words

    [Fact]
    public void AShortenedSchedule_IsNeverSaidToBeAnActualClosing()
    {
        var recorded = HoursChangePresentation.Build(FakeOfficialHistoryLookup.Observed(Day, 14));

        Assert.Equal("Published closing moved 6 hours earlier", recorded.Headline);
        Assert.DoesNotContain("closed", recorded.MarkText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("This is the published schedule. When the park actually closed isn't recorded.", recorded.CertaintyText);
        Assert.Equal("Oct 10, 2026 at 3:10 PM ET", recorded.ChangeSeenText);
        Assert.Contains("Sep 1, 2026", recorded.OriginalSeenText);
        Assert.StartsWith("Yesterday's published closing was moved 6 hours earlier", HoursChangePresentation.YesterdayText(FakeOfficialHistoryLookup.Observed(Day, 14)));
    }

    [Fact]
    public void TheWords_SayHowSureAChangeIs()
    {
        var suspected = HoursChangePresentation.Build(Known(11, 22));
        var closure = HoursChangePresentation.Build(Known(12, 23));
        var confirmed = HoursChangePresentation.Build(Known(12, 27));

        Assert.Equal(("May have closed 5 hours early", "Suspected", "11 AM – 6 PM", "11 AM – 1 PM"), (suspected.Headline, suspected.CertaintyLabel, suspected.OriginalText, suspected.RevisedText));
        Assert.EndsWith("?", suspected.MarkText);
        Assert.EndsWith("?", suspected.ShortMarkText);
        Assert.Equal(("Changed to closed all day", "Published schedule", "Closed"), (closure.Headline, closure.CertaintyLabel, closure.RevisedText));
        Assert.Equal(("Closed 6 hours early", "Early closing confirmed"), (confirmed.Headline, confirmed.CertaintyLabel));
        Assert.All([suspected, closure, confirmed], p => Assert.Equal("Not recorded", p.ChangeSeenText));
        Assert.Contains("not confirmed", HoursChangePresentation.YesterdayText(Known(11, 22)));
    }

    [Fact]
    public void KnownDates_SayWhereTheirFirstHoursComeFrom()
    {
        static HoursChangePresentation Of(int month, int day) => HoursChangePresentation.Build(KnownParkHoursChanges.All.Single(c => c.Date == new DateOnly(2026, month, day)));

        Assert.Equal(("Closed 6 hours early", "10 AM – 8 PM", "From Admissions' record of early closings"), (Of(7, 23).Headline, Of(7, 23).OriginalText, Of(7, 23).OriginalSeenText));
        Assert.Equal(("Closed 9 hours early", "11 AM – 12 AM", "From the day's official event times"), (Of(10, 10).Headline, Of(10, 10).OriginalText, Of(10, 10).OriginalSeenText));
        Assert.Equal("Official schedule saved Oct 17, 2026", Of(11, 22).OriginalSeenText);

        var planned = Of(12, 24);
        Assert.Equal(("12 PM – 8 PM", "Planned hours, from Admissions", "Closed", "Closure confirmed"), (planned.OriginalText, planned.OriginalSeenText, planned.RevisedText, planned.CertaintyLabel));
        Assert.Equal("Early closing confirmed. The park closed at 7 PM; the website last showed 7:30 PM.", Of(8, 2).CertaintyText);
        Assert.EndsWith("Planned: 12 PM – 8 PM.", HoursChangePresentation.YesterdayText(KnownParkHoursChanges.All.Single(c => c.Date == new DateOnly(2026, 12, 24))));
    }

    [Fact]
    public void WithoutAChange_ThePanelSaysWhatThisComputerKnows()
    {
        string? Text(ParkHoursHistoryState state, DateOnly today) =>
            HoursChangePresentation.CoverageText(new ParkHoursDayHistory(Day, state, Since: FakeOfficialHistoryLookup.Since), Day, today);

        Assert.Equal("No change recorded on this computer since Sep 1, 2026.", Text(ParkHoursHistoryState.NoChangeRecorded, Day));
        Assert.Equal("This computer has no record of whether these hours changed.", Text(ParkHoursHistoryState.NotRecorded, Day));
        Assert.Null(Text(ParkHoursHistoryState.NotRecorded, Day.AddDays(-1))); // still to come
        Assert.Contains("after the day", Text(ParkHoursHistoryState.FirstSeenAfterwards, Day));
        Assert.Contains("can't be read", Text(ParkHoursHistoryState.Unreadable, Day));
        Assert.Contains("couldn't be read", HoursChangePresentation.CoverageText(null, Day, Day));
    }

    // ------------------------------------------------------------------ day cell

    [Fact]
    public void ADayCell_MarksTheChange_AndAMissingFinalPassdown_AlsoInItsName()
    {
        var day = FakeOperationsCalendarService.DefaultSnapshot(new DateOnly(2026, 10, 1), Day).Days.Single(d => d.Date == Day) with
        {
            HoursChange = FakeOfficialHistoryLookup.Observed(Day, 14),
            IsMissingFinalPassdown = true,
        };
        var cell = new OperationsCalendarDayViewModel(day, isSelected: false, _ => { });

        Assert.True(cell.HasHoursChange);
        Assert.Equal("No final Passdown", cell.PassdownCellText);
        Assert.Contains("Published closing moved 6 hours earlier. First hours 10 AM – 8 PM. Final hours 10 AM – 2 PM", cell.AutomationName);
        Assert.Contains("No final Passdown", cell.AutomationName);
    }

    // ------------------------------------------------------------------ lookup

    private static async Task<(OperationsCalendarViewModel Calendar, CalendarLookupViewModel Lookup, FakeOfficialHistoryLookup Service)> CalendarWithLookup()
    {
        var service = new FakeOfficialHistoryLookup();
        var calendar = new OperationsCalendarViewModel(new FakeOperationsCalendarService(), new FakeClock(new DateTimeOffset(2026, 12, 31, 15, 0, 0, TimeSpan.Zero)), historyLookup: service);
        await calendar.PendingLoad;
        return (calendar, calendar.Lookup!, service);
    }

    private static async Task Search(CalendarLookupViewModel lookup, string query)
    {
        lookup.QueryText = query;
        await lookup.PendingSearch;
    }

    [Fact]
    public async Task ClosedEarly_ListsTheDates_AndChoosingOneOpensItsMonth()
    {
        var (calendar, lookup, service) = await CalendarWithLookup();
        service.Respond = FakeOfficialHistoryLookup.ClosedEarly;

        await Search(lookup, "closed early");
        Assert.True(lookup.HasResults);
        Assert.Equal(3, lookup.Changes.Count);
        Assert.Equal("Suspected", lookup.Changes[^1].Change.CertaintyLabel);
        Assert.Contains("since Sep 1, 2026", lookup.HoursNoteText);
        Assert.Null(lookup.DealsNoteText); // the words asked for hours

        lookup.Changes[^1].OpenCommand.Execute(null);
        await calendar.PendingLoad;
        Assert.Equal((new DateOnly(2026, 11, 22), new DateOnly(2026, 11, 1)), (calendar.SelectedDate, calendar.DisplayedMonth));
        Assert.False(lookup.HasResults);
        Assert.Empty(lookup.QueryText);
    }

    [Fact]
    public async Task ADate_IsAnsweredInOneLine_WhileTheMonthStays()
    {
        var (_, lookup, service) = await CalendarWithLookup();
        service.Respond = query => FakeOfficialHistoryLookup.Empty(query) with { AsksForOffers = false, Date = new(new(2026, 11, 22), ParkHoursHistoryState.Changed, Known(11, 22)) };

        await Search(lookup, "Nov 22");

        Assert.False(lookup.HasResults);
        Assert.Equal("Sunday, November 22, 2026: May have closed 5 hours early. 11 AM – 6 PM at first, 11 AM – 1 PM at last.", lookup.DateAnswerText);
    }

    [Fact]
    public async Task NoMatch_AndNothingSaved_AreWordedDifferently()
    {
        var (_, lookup, _) = await CalendarWithLookup();

        await Search(lookup, "parade");

        Assert.Equal("This computer has no saved Pass Perks yet, so it can't tell.", lookup.PerksNoteText);
        Assert.Equal("No match among the deals seen since Sep 1, 2026. Earlier ones aren't known.", lookup.DealsNoteText);
    }

    [Fact]
    public async Task AnOfferThatComesWithTheApplication_IsNotSaidToBeSeen()
    {
        var (_, lookup, service) = await CalendarWithLookup();
        service.Respond = query => FakeOfficialHistoryLookup.Empty(query) with { Deals = new RecordedOffers(KnownOffers.Deals, null) };

        await Search(lookup, "all deals");

        Assert.Equal([.. Enumerable.Repeat("Saved from the website Dec 31, 2026", 2), .. Enumerable.Repeat("Saved from the website Nov 21, 2026", 3), "Saved from the website Aug 20, 2026"], lookup.Deals.Select(d => d.SeenText));
    }

    [Fact]
    public async Task AFailedRead_IsSaid_AndTheNextSearchWorks()
    {
        var (_, lookup, service) = await CalendarWithLookup();
        service.Respond = _ => throw new InvalidOperationException("synthetic");
        await Search(lookup, "deals");
        Assert.NotNull(lookup.ErrorText);
        Assert.False(lookup.HasResults);

        service.Respond = FakeOfficialHistoryLookup.AllDeals;
        await Search(lookup, "all deals");
        Assert.Null(lookup.ErrorText);
        Assert.Equal(2, lookup.Deals.Count);

        await Search(lookup, "a");
        Assert.False(lookup.HasResults);
        Assert.Equal(["deals", "all deals"], service.Queries);
    }
}
