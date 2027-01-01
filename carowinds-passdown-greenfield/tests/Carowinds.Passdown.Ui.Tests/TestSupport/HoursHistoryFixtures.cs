using Carowinds.Passdown.Application.HoursHistory;

namespace Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>RC.19 Stage 5: synthetic records of changed hours, and a scripted lookup over them.</summary>
internal sealed class FakeOfficialHistoryLookup : IOfficialHistoryLookup
{
    /// <summary>One of each certainty: a suspected early closing, a closure and a confirmed early closing.</summary>
    public static IReadOnlyList<ParkHoursChange> ThreeDates { get; } =
    [
        Known(11, 22) with { Certainty = HoursChangeCertainty.Suspected },
        Known(12, 23) with { Certainty = HoursChangeCertainty.Recorded },
        Known(12, 27),
    ];

    private static ParkHoursChange Known(int month, int day) => KnownParkHoursChanges.All.Single(change => change.Date == new DateOnly(2026, month, day));

    public static readonly DateTimeOffset Since = new(2026, 9, 1, 14, 0, 0, TimeSpan.Zero);

    public List<string> Queries { get; } = [];

    public Func<string, HistoryLookupResult> Respond { get; set; } = query => Empty(query);

    public RecordedOffers DealsOnDate { get; set; } = RecordedOffers.NotRecorded;

    public Task<HistoryLookupResult> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        Queries.Add(query);
        return Task.FromResult(Respond(query));
    }

    public Task<RecordedOffers> GetDealsSeenAsync(DateOnly date, CancellationToken cancellationToken = default) => Task.FromResult(DealsOnDate);

    public RecordedOffers Perks { get; set; } = RecordedOffers.NotRecorded;

    public RecordedOffers Deals { get; set; } = RecordedOffers.NotRecorded;

    public ParkHoursChangesOverview Changes { get; set; } = new([], null, false);

    public Func<DateOnly, ParkHoursDayHistory>? Hours { get; set; }

    public Exception? ReadError { get; set; }

    public Task<RecordedOffers> GetOffersAsync(RecordedOfferKind kind, CancellationToken cancellationToken = default) =>
        ReadError is { } error ? Task.FromException<RecordedOffers>(error) : Task.FromResult(kind == RecordedOfferKind.PassPerks ? Perks : Deals);

    public Task<ParkHoursChangesOverview> GetChangesAsync(CancellationToken cancellationToken = default) =>
        ReadError is { } error ? Task.FromException<ParkHoursChangesOverview>(error) : Task.FromResult(Changes);

    public Task<ParkHoursDayHistory> GetHoursAsync(DateOnly date, CancellationToken cancellationToken = default) =>
        Task.FromResult(Hours?.Invoke(date) ?? new ParkHoursDayHistory(date, ParkHoursHistoryState.NotRecorded, null, null));

    /// <summary>Synthetic records for History: a deal with an earlier price, an ended one and a perk with official dates.</summary>
    public static FakeOfficialHistoryLookup WithRecords()
    {
        PublishedOfferField[] bundle = [new("Name", "Synthetic Family Bundle"), new("Price", "$129.00"), new("Regular price", "$180.00"), new("Buy by", "Offer ends January 3, 2027", true), new("Terms", "Four tickets for one visit.\nNot valid with other offers.")];
        return new FakeOfficialHistoryLookup
        {
            Changes = new([Observed(new DateOnly(2026, 12, 29), 17), .. ThreeDates.Reverse()], Since, false),
            Deals = new(
            [
                new RecordedOffer("Synthetic Family Bundle", Since, Since.AddDays(120), true)
                {
                    Key = "bundle", Fields = bundle, CurrentSince = Since.AddDays(80),
                    Earlier = [new(Since.AddDays(79), [bundle[0], new("Price", "$149.00"), bundle[2], bundle[4]])],
                },
                new RecordedOffer("Synthetic Mug Monday", Since.AddDays(5), Since.AddDays(30), false)
                {
                    Key = "mug", NoLongerListedSince = Since.AddDays(31), Fields = [new("Name", "Synthetic Mug Monday"), new("Price", "$20.00")],
                },
            ], Since) { LastCheckedAt = Since.AddDays(120) },
            Perks = new(
            [
                new RecordedOffer("Synthetic Free Churro", Since.AddDays(61), Since.AddDays(90), false)
                {
                    Key = "churro", Group = "November Perks", NoLongerListedSince = Since.AddDays(91), CurrentSince = Since.AddDays(61),
                    Fields = [new("Name", "Synthetic Free Churro"), new("Dates", "November 1 - November 30", true), new("Description", "Passholders can redeem one (1).")],
                },
            ], Since.AddDays(61)) { LastCheckedAt = Since.AddDays(120) },
        };
    }

    /// <summary>Synthetic perks of two months, the older one seen last.</summary>
    public static RecordedOffers PerksOfTwoMonths { get; } = new(
        [
            new RecordedOffer("Synthetic Free Churro", Since.AddDays(61), Since.AddDays(121), true) { Key = "churro", Month = new(2026, 11, 1), Group = "November Perks" },
            new RecordedOffer("Synthetic Free Cocoa", Since.AddDays(91), Since.AddDays(120), true) { Key = "cocoa", Month = new(2026, 12, 1), Group = "December Perks" },
            new RecordedOffer("Synthetic Photo", Since.AddDays(91), Since.AddDays(119), false) { Key = "photo", Month = new(2026, 12, 1), Group = "December Perks" },
        ], Since);

    public static HistoryLookupResult Empty(string query) => new(query, null, false, [], Since, true, RecordedOffers.NotRecorded, new RecordedOffers([], Since));

    public static HistoryLookupResult ClosedEarly(string query) => Empty(query) with { AsksForHours = true, Changes = ThreeDates.Reverse().ToList() };

    public static HistoryLookupResult AllDeals(string query) => Empty(query) with { Deals = SampleDeals };

    public static RecordedOffers SampleDeals { get; } = new(
        [
            new RecordedOffer("Synthetic Family Bundle", Since, Since.AddDays(46), true),
            new RecordedOffer("Synthetic Mug Monday", Since.AddDays(5), Since.AddDays(30), false),
        ], Since);

    /// <summary>A change this computer saw itself: 10 AM – 8 PM, then the given closing, first seen at 3:10 PM Eastern on the day.</summary>
    public static ParkHoursChange Observed(DateOnly date, int closes) => ParkHoursChange.From(new ParkHoursRecord(date, Since,
    [
        new ParkHoursSeen(new(new(10, 0), new(20, 0)), Since, At(date, 13, 40)),
        new ParkHoursSeen(new(new(10, 0), new(closes, 0)), At(date, 19, 10), At(date, 19, 10)),
    ]))!;

    private static DateTimeOffset At(DateOnly date, int hour, int minute) => new(date.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.Zero);
}
