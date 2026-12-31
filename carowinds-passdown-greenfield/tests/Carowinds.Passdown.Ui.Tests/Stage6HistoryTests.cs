using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.HoursHistory;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>RC.19 Stage 6 (spec §14.5): History's Changed hours, Pass Perks and Deals, beside the untouched finalized Passdowns.</summary>
public class Stage6HistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Finalized = new(2026, 11, 5);

    private static OfficialHistoryViewModel Official(FakeOfficialHistoryLookup lookup) => new(lookup, new FakeClock(Now));

    internal static async Task<OfficialHistoryViewModel> Shown(FakeOfficialHistoryLookup lookup, HistorySection section, string search = "")
    {
        var vm = Official(lookup);
        vm.ShowCommand.Execute(section);
        await vm.PendingLoad;
        vm.SearchText = search;
        await vm.PendingLoad;
        return vm;
    }

    internal static PassdownHistoryViewModel History(OfficialHistoryViewModel official) => new(
        new FakePassdownHistoryService { Summaries = [new FinalizedPassdownSummary(Finalized, Now, FinalizationOrigin.Scheduled, true, 100)] },
        new FakeFinalizedPassdownPdfRetrievalService(), official: official);

    [Fact]
    public async Task Deals_ShowThePreviousAndRevisedPrice_AndKeepOfficialDatesApartFromSeenDays()
    {
        var vm = await Shown(FakeOfficialHistoryLookup.WithRecords(), HistorySection.Deals);

        Assert.Equal(["Synthetic Family Bundle", "Synthetic Mug Monday"], vm.Rows.Select(r => r.TitleText));
        Assert.Equal("Changed", vm.Rows[0].TagText);
        var offer = vm.Offer!;
        var revision = Assert.Single(offer.Revisions);
        Assert.Equal("Change seen Nov 20, 2026", revision.HeadingText);
        Assert.Equal([new("Price", "$149.00", "$129.00"), new("Buy by", "Not stated", "Offer ends January 3, 2027")], revision.Changes);
        Assert.Equal([new("Buy by", "Offer ends January 3, 2027")], offer.OfficialDates);
        Assert.Equal([new("First seen", "Sep 1, 2026"), new("Last seen", "Dec 30, 2026")], offer.Seen);
        Assert.Contains("Recording began the day it was first seen", offer.StartNote);

        vm.SelectedRow = vm.Rows[1];
        Assert.Equal("No longer listed", vm.Offer!.StateText);
        Assert.Contains(new HistoryFact("First missing", "Oct 2, 2026"), vm.Offer.Seen);
        Assert.Contains("isn't known", vm.Offer.RevisionNote); // recorded before revisions were kept
    }

    [Fact]
    public void AnOfferThatComesWithTheApplication_IsNotSaidToBeSeenByThisComputer()
    {
        var shown = OfferHistoryPresentation.Build(KnownOffers.Deals[0], RecordedOffers.NotRecorded);

        Assert.Equal(("Renewal Special", "On the official website Dec 31, 2026"), (shown.Title, shown.StateText));
        Assert.Equal([new("Saved from the website", "Dec 31, 2026")], shown.Seen);
        Assert.Equal("Where this comes from", shown.SeenHeading);
        Assert.Contains("didn't record it itself", shown.StartNote);
        Assert.Contains(shown.OfficialDates, fact => fact.Value.StartsWith("Renew 12/1-12/31", StringComparison.Ordinal));
        Assert.DoesNotContain("can't tell", HistoryCoverage.Offers(new RecordedOffers(KnownOffers.Deals, null), RecordedOfferKind.Deals, HistoryQuery.Parse("", new(2027, 1, 5))));
    }

    [Fact]
    public async Task Perks_AreGroupedByMonth_NewestFirst()
    {
        var lookup = FakeOfficialHistoryLookup.WithRecords();
        lookup.Perks = FakeOfficialHistoryLookup.PerksOfTwoMonths;

        var vm = await Shown(lookup, HistorySection.PassPerks);

        Assert.Equal(["December 2026", "Synthetic Free Cocoa", "Synthetic Photo", "November 2026", "Synthetic Free Churro"], vm.ListItems.Select(row => row.TitleText));
        Assert.Equal([true, false, false, true, false], vm.ListItems.Select(row => row.IsHeading));
        Assert.Equal("3", vm.CountText); // the months don't count
        Assert.Equal("Synthetic Free Cocoa", vm.SelectedRow!.TitleText);

        vm.SearchText = "churro";
        await vm.PendingLoad;
        Assert.Equal(["November 2026", "Synthetic Free Churro"], vm.ListItems.Select(row => row.TitleText));

        vm.ShowCommand.Execute(HistorySection.Deals);
        await vm.PendingLoad;
        Assert.DoesNotContain(vm.ListItems, row => row.IsHeading);
    }

    [Fact]
    public async Task AMonth_ClosesAndOpens_KeepsItsPage_AndASearchOpensIt()
    {
        var lookup = FakeOfficialHistoryLookup.WithRecords();
        lookup.Perks = FakeOfficialHistoryLookup.PerksOfTwoMonths;
        var vm = await Shown(lookup, HistorySection.PassPerks);
        var december = vm.ListItems[0];
        Assert.Equal(("2 perks", "Expanded"), (december.DetailText, december.Month!.StateText));

        vm.ToggleMonthCommand.Execute(december);
        Assert.Equal(["December 2026", "November 2026", "Synthetic Free Churro"], vm.ListItems.Select(row => row.TitleText));
        Assert.Equal(("Collapsed", december, "Synthetic Free Cocoa", "3"), (december.Month.StateText, vm.SelectedRow, vm.Offer!.Title, vm.CountText));

        vm.Refresh();
        await vm.PendingLoad;
        Assert.Equal((3, december, "Synthetic Free Cocoa"), (vm.ListItems.Count, vm.SelectedRow, vm.Offer!.Title));

        vm.ToggleMonthCommand.Execute(december);
        Assert.Equal(["December 2026", "Synthetic Free Cocoa", "Synthetic Photo", "November 2026", "Synthetic Free Churro"], vm.ListItems.Select(row => row.TitleText));

        vm.ToggleMonthCommand.Execute(december);
        vm.SearchText = "photo";
        await vm.PendingLoad;
        Assert.Equal(["December 2026", "Synthetic Photo"], vm.ListItems.Select(row => row.TitleText));
        vm.SearchText = string.Empty;
        await vm.PendingLoad;
        Assert.Equal(5, vm.ListItems.Count);
    }

    [Fact]
    public async Task AClosureWithoutKnownHours_IsPlannedToBeOpen_BesideAPassdownToo()
    {
        var closed = KnownParkHoursChanges.All.Single(c => c.FirstHours == FirstHoursSource.Unknown);
        var lookup = FakeOfficialHistoryLookup.WithRecords();
        lookup.Hours = date => new ParkHoursDayHistory(date, ParkHoursHistoryState.Changed, closed);
        var vm = await Shown(lookup, HistorySection.Deals);

        vm.ShowDay(closed.Date);
        await vm.PendingDay;

        Assert.Contains("Planned to be open at first, Closed at last", vm.DayRecords!.HoursText);
    }

    [Fact]
    public void AnEndThatWasNotRecorded_AndACheckThatCouldNotTell_SaySo()
    {
        var offer = new RecordedOffer("Synthetic", Now, Now, false);
        var all = new RecordedOffers([offer], Now);

        Assert.Contains(new HistoryFact("First missing", "Not recorded"), OfferHistoryPresentation.Build(offer, all).Seen);
        var unsure = OfferHistoryPresentation.Build(offer with { IsUnconfirmed = true }, all);
        Assert.DoesNotContain("No longer", unsure.StateText);
        Assert.DoesNotContain(unsure.Seen, fact => fact.Label == "First missing");
    }

    [Fact]
    public async Task NoMatch_BeforeRecording_AndNeverRecorded_AreDifferentAnswers()
    {
        var lookup = FakeOfficialHistoryLookup.WithRecords();

        var noMatch = await Shown(lookup, HistorySection.Deals, "parking");
        Assert.Empty(noMatch.Rows);
        Assert.Null(noMatch.Offer);
        Assert.StartsWith("No match among the deals seen since Sep 1, 2026.", noMatch.CoverageText);

        Assert.EndsWith("so it can't tell.", (await Shown(lookup, HistorySection.Deals, "Jul 2026")).CoverageText);
        Assert.EndsWith("so it can't tell.", (await Shown(lookup, HistorySection.Deals, "Feb 2, 2027")).CoverageText);

        lookup.Deals = RecordedOffers.NotRecorded;
        Assert.Equal("This computer has no saved deals yet, so it can't tell.", (await Shown(lookup, HistorySection.Deals)).CoverageText);
        lookup.Deals = RecordedOffers.NotRecorded with { HasUnreadable = true };
        Assert.Contains("can't be read", (await Shown(lookup, HistorySection.Deals)).CoverageText);
    }

    [Fact]
    public async Task ChangedHours_ReuseTheRecordedChanges_AndAnswerADateWithoutOne()
    {
        var lookup = FakeOfficialHistoryLookup.WithRecords();
        lookup.Hours = date => new(date, ParkHoursHistoryState.NoChangeRecorded, null, FakeOfficialHistoryLookup.Since);

        var vm = await Shown(lookup, HistorySection.ChangedHours);
        Assert.Equal(4, vm.Rows.Count);
        Assert.True(vm.HasHours);

        vm.SearchText = "Nov 22";
        await vm.PendingLoad;
        Assert.Equal(new DateOnly(2026, 11, 22), vm.Hours!.Date);
        Assert.Contains("not confirmed", vm.Hours.CertaintyText);

        vm.SearchText = "Dec 1";
        await vm.PendingLoad;
        Assert.Empty(vm.Rows);
        Assert.Null(vm.Hours);
        Assert.Contains("No change recorded on this computer since Sep 1, 2026.", vm.DayAnswerText);
    }

    [Fact]
    public async Task TheChoiceStaysWhileItIsListed_AndAnErrorSaysSoWithoutOldRows()
    {
        var lookup = FakeOfficialHistoryLookup.WithRecords();
        var vm = await Shown(lookup, HistorySection.Deals);
        vm.SelectedRow = vm.Rows[1];
        vm.Refresh();
        await vm.PendingLoad;
        Assert.Equal("Synthetic Mug Monday", vm.Offer!.Title);

        lookup.ReadError = new IOException("synthetic");
        vm.Refresh();
        await vm.PendingLoad;
        Assert.NotNull(vm.ErrorText);
        Assert.Empty(vm.Rows);
        Assert.Null(vm.Offer);
    }

    [Fact]
    public async Task AFinalizedPassdown_ShowsTheRecordsOfItsDateBesideIt()
    {
        var official = Official(FakeOfficialHistoryLookup.WithRecords());
        var history = History(official);
        await history.PendingLoad;
        Assert.False(official.HasDayRecords);

        history.SelectedItem = history.HistoryItems[0];
        await history.PendingDetailLoad;
        await official.PendingDay;

        Assert.Equal(["Synthetic Free Churro"], official.DayRecords!.Perks);
        Assert.Equal(["Synthetic Family Bundle"], official.DayRecords.Deals);
        Assert.Contains("no record", official.DayRecords.HoursText);
    }

    [Fact]
    public async Task ADateAskedForFromTheCalendar_OpensThePassdowns_AndAChangeOpensTheCalendar()
    {
        var official = await Shown(FakeOfficialHistoryLookup.WithRecords(), HistorySection.ChangedHours);
        var history = History(official);
        await history.PendingLoad;
        var calendar = new OperationsCalendarViewModel(new FakeOperationsCalendarService(), new FakeClock(Now));
        var main = new MainViewModel(
            new OperationsDashboardViewModel(new FakeOperationsDashboardService()), calendar, new AssociateViewModel(new FakeAssociatePassdownService(), new FakeClock(Now)),
            new OperationalNotesViewModel(new FakeOperationalNotesService(), new FakeClock(Now)), history,
            new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(), new FakePersonalSyncCoordinator()));

        official.SelectedRow = official.Rows[^1];
        official.OpenInCalendarCommand.Execute(null);
        Assert.Equal((AppSection.OperationsCalendar, new DateOnly(2026, 11, 22)), (main.SelectedSection, calendar.SelectedDate));

        await history.SelectByDateAsync(Finalized);
        Assert.True(history.ShowPassdowns);
        Assert.Equal(Finalized, history.SelectedItem!.PassdownDate);
    }
}
