namespace Carowinds.Passdown.Application.HoursHistory;

/// <summary>
/// The Season Pass offers on the official pass page on 2026-12-31, their last day, saved at the owner's request before a version that records them was
/// in use. In the official words. Part of the application, not written into any computer's records.
/// </summary>
public static class KnownOffers
{
    private static readonly DateTimeOffset Saved = new(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);

    public static IReadOnlyList<RecordedOffer> Deals { get; } =
    [
        new("Renewal Special", Saved, Saved, false)
        {
            Key = "known:2026-12:renewal-special",
            IsFromApplication = true,
            OfficialStart = new(2026, 12, 1),
            Fields =
            [
                new("Name", "Renewal Special"),
                new("Offer", "Renew 12/1-12/31 and get a free Daily Fast Lane Plus to use any day through Labor Day 2027.", true),
                new("Passes", "Gold Pass\nPrestige Pass: Renewals Just $239"),
            ],
        },
        new("Free Upgrade to Gold", Saved, Saved, false)
        {
            Key = "known:2026-12:free-upgrade-to-gold",
            IsFromApplication = true,
            Fields =
            [
                new("Name", "Free Upgrade to Gold"),
                new("Buy by", "Offer Extended! Free Upgrade to Gold Ends 12/31", true),
                new("Price", "Gold Pass $95, same as Silver Pass"),
                new("Regular price", "$109"),
                new("Savings", "Save $14"),
            ],
        },
    ];
}
