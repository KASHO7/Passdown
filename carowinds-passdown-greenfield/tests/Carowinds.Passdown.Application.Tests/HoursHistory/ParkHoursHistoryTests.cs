using System.Text.Json;
using Carowinds.Passdown.Application.HoursHistory;
using Carowinds.Passdown.Application.PassPerks;
using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Application.Seasons;
using Carowinds.Passdown.Application.Tests.TestSupport;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Promotions;
using Carowinds.Passdown.Domain.Retrieval;

namespace Carowinds.Passdown.Application.Tests.HoursHistory;

/// <summary>RC.19 Stage 5 (spec §9.4): what a change of the official hours is called, what is known of each date, and the offline lookup.</summary>
public class ParkHoursHistoryTests
{
    private static readonly DateOnly Day = new(2027, 4, 10);

    /// <summary>10 AM Eastern on the operating day.</summary>
    private static readonly DateTimeOffset Morning = new(2027, 4, 10, 14, 0, 0, TimeSpan.Zero);

    private static PublishedHours H(int opens, int closes) => new(new TimeOnly(opens, 0), new TimeOnly(closes, 0));

    private static ParkHoursChange Change(params (PublishedHours Hours, DateTimeOffset First, DateTimeOffset Last)[] seen) =>
        ParkHoursChange.From(new ParkHoursRecord(Day, seen[0].First, seen.Select(s => new ParkHoursSeen(s.Hours, s.First, s.Last)).ToList()))!;

    // ------------------------------------------------------------------ classification

    [Fact]
    public void ShorterHoursFirstSeenOnTheDay_AreAnEarlierClosing_OnlyAsPublished()
    {
        var change = Change((H(12, 20), Morning.AddDays(-20), Morning), (H(12, 14), Morning.AddHours(4), Morning.AddHours(5)));

        Assert.Equal((HoursChangeKind.EarlierClosing, 360, HoursChangeCertainty.Recorded), (change.Kind, change.Minutes, change.Certainty));
        Assert.Equal((H(12, 20), H(12, 14)), (change.Original, change.Revised));
    }

    [Fact]
    public void ShortenedBeforeTheDay_OrWhileTheApplicationWasClosed_IsAnOrdinaryRevision()
    {
        Assert.Equal(HoursChangeKind.Revised, Change((H(12, 20), Morning.AddDays(-20), Morning.AddDays(-4)), (H(12, 14), Morning.AddDays(-3), Morning)).Kind);

        // Last seen long two days before, seen short after the day: when it was shortened can't be told.
        Assert.Equal(HoursChangeKind.Revised, Change((H(12, 20), Morning.AddDays(-20), Morning.AddDays(-2)), (H(12, 14), Morning.AddDays(1), Morning.AddDays(1))).Kind);
    }

    [Fact]
    public void TheDayIsTheEasternOne()
    {
        var elevenPmBefore = new DateTimeOffset(2027, 4, 10, 3, 0, 0, TimeSpan.Zero);
        Assert.Equal(HoursChangeKind.Revised, Change((H(12, 20), Morning.AddDays(-9), elevenPmBefore), (H(12, 14), Morning, Morning)).Kind);
        Assert.Equal(HoursChangeKind.EarlierClosing, Change((H(12, 20), Morning.AddDays(-9), elevenPmBefore.AddHours(2)), (H(12, 14), Morning, Morning)).Kind);
    }

    [Fact]
    public void LongerClosedAndMixedChanges_HaveTheirOwnKinds()
    {
        Assert.Equal((HoursChangeKind.Extended, 120), KindOf(H(10, 18), H(10, 20)));
        Assert.Equal((HoursChangeKind.Extended, 60), KindOf(H(10, 18), H(9, 18)));
        Assert.Equal((HoursChangeKind.Extended, 240), KindOf(H(18, 0), H(18, 4))); // past midnight
        Assert.Equal((HoursChangeKind.EarlierClosing, 60), KindOf(H(18, 1), H(18, 0)));
        Assert.Equal((HoursChangeKind.ClosedAllDay, 0), KindOf(H(10, 18), PublishedHours.Closed));
        Assert.Equal((HoursChangeKind.Revised, 0), KindOf(PublishedHours.Closed, H(10, 18)));
        Assert.Equal((HoursChangeKind.Revised, 0), KindOf(H(10, 18), H(12, 21))); // later opening and later closing

        static (HoursChangeKind, int) KindOf(PublishedHours from, PublishedHours to)
        {
            var change = Change((from, Morning.AddDays(-9), Morning), (to, Morning.AddHours(1), Morning.AddHours(1)));
            return (change.Kind, change.Minutes);
        }
    }

    [Fact]
    public void ShortenedAndThenSetBack_IsNoEarlierClosing()
    {
        var change = Change((H(12, 20), Morning.AddDays(-9), Morning), (H(12, 14), Morning.AddHours(1), Morning.AddHours(1)), (H(12, 20), Morning.AddHours(2), Morning.AddHours(2)));

        Assert.Equal(HoursChangeKind.Revised, change.Kind);
        Assert.Equal(3, change.Versions.Count);
    }

    [Theory]
    [InlineData("NotPublished", null)]
    [InlineData("Error", null)]
    [InlineData("Verified", null)]
    [InlineData("Verified", "")]
    [InlineData("Verified", "null")]
    [InlineData("Verified", "{ damaged")]
    [InlineData("Verified", "{}")]
    public void AnswersWithoutHours_SayNothing(string status, string? payload) =>
        Assert.Null(PublishedHours.From(Enum.Parse<RetrievalStatus>(status), payload));

    // ------------------------------------------------------------------ the known dates

    [Fact]
    public void TheKnownDates_KeepTheirEvidence()
    {
        const HoursChangeKind Early = HoursChangeKind.EarlierClosing;
        static PublishedHours Until(int opens, int closes, int minute) => new(new TimeOnly(opens, 0), new TimeOnly(closes, minute));
        Assert.Equal(
            [
                (new DateOnly(2026, 4, 5), Early, 240, H(10, 20), H(10, 16), FirstHoursSource.AdmissionsRecord),
                (new DateOnly(2026, 7, 13), Early, 120, H(10, 21), H(10, 19), FirstHoursSource.AdmissionsRecord),
                (new DateOnly(2026, 7, 23), Early, 360, H(10, 20), H(10, 14), FirstHoursSource.AdmissionsRecord),
                (new DateOnly(2026, 8, 2), Early, 120, H(10, 21), H(10, 19), FirstHoursSource.AdmissionsRecord),
                (new DateOnly(2026, 8, 4), Early, 90, H(10, 20), Until(10, 18, 30), FirstHoursSource.AdmissionsRecord),
                (new DateOnly(2026, 8, 6), Early, 120, H(10, 20), H(10, 18), FirstHoursSource.AdmissionsRecord),
                (new DateOnly(2026, 8, 21), Early, 270, H(10, 21), Until(10, 16, 30), FirstHoursSource.AdmissionsRecord),
                (new DateOnly(2026, 10, 10), Early, 540, H(11, 0), H(11, 15), FirstHoursSource.EventTimes),
                (new DateOnly(2026, 11, 22), Early, 300, H(11, 18), H(11, 13), FirstHoursSource.SavedSchedule),
                (new DateOnly(2026, 12, 23), HoursChangeKind.ClosedAllDay, 0, H(12, 20), PublishedHours.Closed, FirstHoursSource.SavedSchedule),
                (new DateOnly(2026, 12, 24), HoursChangeKind.ClosedAllDay, 0, H(12, 20), PublishedHours.Closed, FirstHoursSource.Owner),
                (new DateOnly(2026, 12, 27), Early, 360, H(12, 20), H(12, 14), FirstHoursSource.SavedSchedule),
            ],
            KnownParkHoursChanges.All.Select(c => (c.Date, c.Kind, c.Minutes, c.Original, c.Revised, c.FirstHours)));
        Assert.Equal([(new DateOnly(2026, 8, 2), new TimeOnly(19, 30))], KnownParkHoursChanges.All.Where(c => c.PublishedCloses is not null).Select(c => (c.Date, c.PublishedCloses!.Value)));
        Assert.All(KnownParkHoursChanges.All, c => Assert.Equal((true, HoursChangeCertainty.Confirmed), (c.IsFoundAfterwards, c.Certainty)));
    }

    // ------------------------------------------------------------------ coverage

    private sealed class Records : IParkHoursHistoryRepository
    {
        public List<StoredParkHoursRecord> Items { get; } = [];

        public Task<IReadOnlyList<StoredParkHoursRecord>> GetRangeAsync(DateOnly start, DateOnly endInclusive, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<StoredParkHoursRecord>>(Items.Where(i => i.Date >= start && i.Date <= endInclusive).ToList());
    }

    private readonly Records _records = new();
    private readonly InMemoryDatedResultRepository _rows = new();
    private readonly InMemoryOfficialReferenceDocumentRepository _documents = new();

    private ParkHoursHistoryService Service => new(_records, _rows);

    private OfficialHistoryLookup Lookup => new(Service, _documents, new FakeClock(new DateTimeOffset(2026, 12, 31, 15, 0, 0, TimeSpan.Zero)));

    private void Add(DateOnly date, params ParkHoursSeen[] seen) => _records.Items.Add(new(date, new ParkHoursRecord(date, seen[0].FirstSeenAt, seen)));

    private static ParkHoursSeen Seen(PublishedHours hours, DateTimeOffset at) => new(hours, at, at);

    [Fact]
    public async Task NoRecord_NoChange_AndFirstSeenAfterwards_AreDifferentAnswers()
    {
        Add(Day, Seen(H(12, 20), Morning.AddDays(-5)));
        Add(Day.AddDays(1), Seen(H(12, 20), Morning.AddDays(9)));
        _records.Items.Add(new(Day.AddDays(2), null));

        var days = await Service.GetRangeAsync(Day.AddDays(-1), Day.AddDays(2));

        Assert.Equal(
            [ParkHoursHistoryState.NotRecorded, ParkHoursHistoryState.NoChangeRecorded, ParkHoursHistoryState.FirstSeenAfterwards, ParkHoursHistoryState.Unreadable],
            days.Values.Select(d => d.State));
        Assert.Equal(Morning.AddDays(-5), days[Day].Since);
        Assert.All(days.Values, d => Assert.Null(d.Change));
    }

    [Fact]
    public async Task KnownDates_AreFoundWithoutAnyRecord_AndOwnTimesAreUsedWhenThereAreSome()
    {
        var date = new DateOnly(2026, 12, 27);
        var before = (await Service.GetRangeAsync(date, date))[date].Change!;
        Assert.True(before.IsFoundAfterwards);

        var at = new DateTimeOffset(2026, 12, 27, 18, 0, 0, TimeSpan.Zero);
        Add(date, Seen(H(12, 20), at), Seen(H(12, 14), at.AddHours(1)));
        var after = (await Service.GetRangeAsync(date, date))[date].Change!;

        Assert.False(after.IsFoundAfterwards);
        Assert.Equal(HoursChangeCertainty.Confirmed, after.Certainty);
        Assert.Equal(at.AddHours(1), after.Versions[^1].FirstSeenAt);
    }

    [Fact]
    public async Task HoursStoredWithoutARecordEntry_StillShowAsAChange()
    {
        Add(Day, Seen(H(12, 20), Morning.AddDays(-5)));
        await _rows.RecordSuccessAsync(new DatedResultKey(SourceCategory.ParkHours, Day),
            new SourceEvidence("Park hours", new Uri("https://www.sixflags.com/carowinds/park-hours"), Morning, RetrievalStatus.Verified, "Synthetic.", RetrievalStrategy.Html, Day, Day, null),
            JsonSerializer.Serialize(new ParkHoursPayload(new(12, 0), new(18, 0), null, null)));

        Assert.Equal(H(12, 18), (await Service.GetRangeAsync(Day, Day))[Day].Change!.Revised);
    }

    // ------------------------------------------------------------------ lookup

    [Theory]
    [InlineData("closed early")]
    [InlineData("Closed EARLY?")]
    [InlineData("closures")]
    public async Task ClosedEarly_FindsTheKnownDates_NewestFirst(string query)
    {
        var result = await Lookup.SearchAsync(query);

        Assert.True(result.AsksForHours);
        Assert.Equal(
            [
                new DateOnly(2026, 12, 27), new(2026, 12, 24), new(2026, 12, 23), new(2026, 11, 22), new(2026, 10, 10), new(2026, 8, 21),
                new(2026, 8, 6), new(2026, 8, 4), new(2026, 8, 2), new(2026, 7, 23), new(2026, 7, 13), new(2026, 4, 5),
            ],
            result.Changes.Select(c => c.Date));
        Assert.Null(result.HoursRecordedSince);
    }

    [Fact]
    public async Task HoursWords_SelectTheirKind()
    {
        Add(new(2026, 12, 19), Seen(H(12, 20), Morning.AddYears(-1)), Seen(H(12, 22), Morning.AddYears(-1).AddDays(1)));

        Assert.Equal([new DateOnly(2026, 12, 19)], (await Lookup.SearchAsync("extended")).Changes.Select(c => c.Date));
        Assert.Equal([new DateOnly(2026, 12, 24), new(2026, 12, 23)], (await Lookup.SearchAsync("closed all day")).Changes.Select(c => c.Date));
        Assert.Equal(13, (await Lookup.SearchAsync("changed hours")).Changes.Count); // twelve known, one recorded
        Assert.NotNull((await Lookup.SearchAsync("extended")).HoursRecordedSince);
    }

    [Theory]
    [InlineData("Nov 22")]
    [InlineData("11/22")]
    [InlineData("november 22, 2026")]
    [InlineData("2026-11-22")]
    [InlineData("11/22/2026")]
    public async Task ADate_IsAnsweredForThatDate(string query)
    {
        var result = await Lookup.SearchAsync(query);

        Assert.Equal(new DateOnly(2026, 11, 22), result.Date!.Date);
        Assert.Equal(HoursChangeCertainty.Confirmed, result.Date.Change!.Certainty);
    }

    [Fact]
    public void ADateWithoutAYear_IsTheNearestOne()
    {
        var today = new DateOnly(2026, 12, 31);
        Assert.Equal(new DateOnly(2027, 1, 3), OfficialHistoryLookup.ParseDate("Jan 3", today));
        Assert.Equal(new DateOnly(2026, 12, 30), OfficialHistoryLookup.ParseDate("yesterday", today));
        Assert.Equal(new DateOnly(2028, 2, 29), OfficialHistoryLookup.ParseDate("Feb 29", new DateOnly(2027, 12, 1)));
        Assert.Null(OfficialHistoryLookup.ParseDate("Feb 30", today));
        Assert.Null(OfficialHistoryLookup.ParseDate("12", today));
    }

    [Fact]
    public async Task NoMatch_AndNothingRecorded_AreDifferentAnswers()
    {
        var none = await Lookup.SearchAsync("giraffe");
        Assert.False(none.HasMatches);
        Assert.Null(none.Deals.RecordedSince);

        await SaveDeals(("Synthetic Mug Monday", 10, 2), ("Synthetic Family Bundle", 30, 0));
        var found = await Lookup.SearchAsync("monday mug");
        Assert.Equal("Synthetic Mug Monday", Assert.Single(found.Deals.Items).Title);
        Assert.False(found.Deals.Items[0].WasListedAtLastCheck);
        Assert.Null(found.Perks.RecordedSince);

        var other = await Lookup.SearchAsync("parking");
        Assert.Empty(other.Deals.Items);
        Assert.Equal(Now.AddDays(-30), other.Deals.RecordedSince);

        Assert.Equal(
            ["Synthetic Family Bundle", "Synthetic Mug Monday", .. KnownOffers.Deals.Select(deal => deal.Title).Order()],
            (await Lookup.SearchAsync("all deals")).Deals.Items.OrderBy(i => i.IsFromApplication).ThenBy(i => i.Title).Select(i => i.Title));
        Assert.Equal(["Renewal Special", "Season Pass Sale"], (await Lookup.SearchAsync("renew")).Deals.Items.Select(i => i.Title));
    }

    [Fact]
    public async Task DealsOfADate_AreThoseSeenAroundIt()
    {
        await SaveDeals(("Synthetic Mug Monday", 10, 2), ("Synthetic Family Bundle", 30, 0));

        // The renewal special itself says 12/1-12/31; the upgrade only when it ends, so it stands on the day its page was saved.
        Assert.Equal(["Synthetic Family Bundle", "Synthetic Mug Monday", "Renewal Special"], (await Lookup.GetDealsSeenAsync(new DateOnly(2026, 12, 25))).Items.OrderBy(i => i.IsFromApplication).ThenBy(i => i.Title).Select(i => i.Title));
        Assert.Equal(["Synthetic Family Bundle", "Free Upgrade to Gold", "Renewal Special"], (await Lookup.GetDealsSeenAsync(new DateOnly(2026, 12, 31))).Items.OrderBy(i => i.IsFromApplication).ThenBy(i => i.Title).Select(i => i.Title));
        Assert.Empty((await Lookup.GetDealsSeenAsync(new DateOnly(2026, 10, 1))).Items);
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 31, 15, 0, 0, TimeSpan.Zero);

    private Task SaveDeals(params (string Title, int FirstDaysAgo, int LastDaysAgo)[] deals) => _documents.SaveSuccessAsync(
        OfficialReferenceDocumentIds.Deals,
        new SourceEvidence("Deals", new Uri("https://www.sixflags.com/carowinds/deals"), Now, RetrievalStatus.Verified, "Synthetic.", RetrievalStrategy.Html, null, null, null),
        OfficialSeasonJson.Serialize(new OfficialDealsDocument(deals.Select(d => new OfficialPromotion
        {
            PromotionId = d.Title,
            Title = d.Title,
            PrimarySourceUrl = new Uri("https://www.sixflags.com/carowinds/deals"),
            FirstSeenAt = Now.AddDays(-d.FirstDaysAgo),
            LastVerifiedAt = Now.AddDays(-d.LastDaysAgo),
        }).ToList())));
}
