using Carowinds.Passdown.Application.HoursHistory;

namespace Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>RC.19 Stage 5: synthetic records of changed hours, and a scripted lookup over them.</summary>
internal sealed class FakeOfficialHistoryLookup : IOfficialHistoryLookup
{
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

    public static HistoryLookupResult Empty(string query) => new(query, null, false, [], Since, true, RecordedOffers.NotRecorded, new RecordedOffers([], Since));

    public static HistoryLookupResult ClosedEarly(string query) => Empty(query) with { AsksForHours = true, Changes = KnownParkHoursChanges.All.Reverse().ToList() };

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
