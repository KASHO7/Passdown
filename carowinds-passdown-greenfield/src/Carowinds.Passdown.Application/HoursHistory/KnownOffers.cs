namespace Carowinds.Passdown.Application.HoursHistory;

/// <summary>
/// Pass Perks and deals of 2026 the official website published, from pages saved on the stated days (owner's requests of 2026-12-31). In the official words.
/// Part of the application, not written into any computer's records; one a computer recorded itself takes the place of the one here.
/// Not complete: the perks of the other months were no longer on the website.
/// </summary>
public static class KnownOffers
{
    private const string Terms = "Offer valid at your home park. Pass Perks Terms & Conditions apply.";
    private static readonly DateTimeOffset Aug20 = new(2026, 8, 20, 18, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Nov21 = new(2026, 11, 21, 18, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dec31 = new(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly NewYear = new(2027, 1, 3);

    public static IReadOnlyList<RecordedOffer> Deals { get; } =
    [
        Deal("renewal-special", "Renewal Special", Dec31, new(2026, 12, 1), new(2026, 12, 31),
            new("Offer", "Renew 12/1-12/31 and get a free Daily Fast Lane Plus to use any day through Labor Day 2027.", true),
            new("Passes", "Gold Pass\nPrestige Pass: Renewals Just $239")),
        Deal("free-upgrade-to-gold", "Free Upgrade to Gold", Dec31, null, new(2026, 12, 31),
            new("Buy by", "Offer Extended! Free Upgrade to Gold Ends 12/31", true),
            new("Price", "Gold Pass $95, same as Silver Pass"), new("Regular price", "$109"), new("Savings", "Save $14")),
        Deal("black-friday", "Black Friday Deal", Nov21, null, new(2026, 11, 27),
            new("Buy by", "Hurry! Black Friday Deal Ends 11/27", true),
            new("Price", "Silver Pass $69"),
            new("Terms", "Buy a Silver Pass during the Black Friday Deal and get a FREE Bring-A-Friend ticket. Use by 1/3/27.")),
        Deal("silver-bundle", "2027 Silver Pass Bundle", Nov21, null, new(2026, 11, 27),
            new("Buy by", "Hurry! Black Friday Deal Ends 11/27", true),
            new("Price", "$159"), new("Regular price", "$287"), new("Savings", "Save $128"),
            new("Description", "Silver Pass with the All Season Dining & Drink Plan"),
            new("Terms", "Get a FREE Bring-A-Friend ticket. Use by 1/3/27.")),
        Deal("resorts-black-friday", "Resorts Black Friday Deal", Nov21, null, new(2026, 11, 30),
            new("Buy by", "Book by November 30, 2026", true),
            new("Valid for visits", "Valid on select nights November 2, 2026 \u2013 December 30, 2027", true),
            new("Price", "Book 2 nights, get the 3rd Night FREE"), new("Savings", "Save up to $199"),
            new("Description", "Carowinds Camp Wilderness")),
        Deal("season-pass-sale", "Season Pass Sale", Aug20, null, new(2026, 9, 7),
            new("Buy by", "Prices go up Sept. 7", true),
            new("Price", "2027 Gold Pass $89\n2027 Prestige Pass $229"), new("Regular price", "Gold $115\nPrestige $275"),
            new("Savings", "Gold: Save $26\nPrestige: Save $46"),
            new("Terms", "Gold: Renew by 9/7 and get a FREE Bring-A-Friend Ticket")),
    ];

    public static IReadOnlyList<RecordedOffer> Perks { get; } =
    [
        December("FREE Bring-A-Friend Perk", "December 24", new(2026, 12, 24), new(2026, 12, 24),
            "Passholders and members can redeem one (1) FREE Bring-A-Friend Perk by scanning your season pass or membership at the park entrance. Offer valid at your home park on the listed offer date. Pass Perks Terms & Conditions apply."),
        December("25% Off Overnight Stay at Carowinds Camp Wilderness", "Book by December 31", new(2026, 12, 1), new(2026, 12, 31),
            "New Reservations. 25% Off Overnight Stay when you stay at Carowinds Camp Wilderness from December 2 to May 26. Promo code PASS."),
        December("$3 Off Hot Chocolate Souvenir Cup", "December 1 - January 3", new(2026, 12, 1), NewYear,
            Redeem("$3 Off Hot Chocolate Souvenir Cup", "This offer does not stack with your Season Pass discount. " + Terms)),
        December("Passholder Exclusive Item: Dotchos", "December 1 - January 3", new(2026, 12, 1), NewYear,
            "A fun treat! Dunk crispy waffle cone chips in creamy fudge and coat in your favorite Dippin' Dots flavor! Passholders and members can purchase one (1) Passholder Exclusive Item: Dotchos by scanning your season pass or membership at any participating location. " + Terms),
        December("$2 Off Holiday Funnel Cake", "December 1 - December 31", new(2026, 12, 1), new(2026, 12, 31), Redeem("$2 Off Holiday Funnel Cake", Terms)),
        December("Save 20% When You Spend $50+ On Retail", "December 1 - December 31", new(2026, 12, 1), new(2026, 12, 31), Redeem("Save 20% When You Spend $50+ On Retail", Terms)),
        December("20% Off Game Play", "December 1 - January 3", new(2026, 12, 1), NewYear, Redeem("20% Off Game Play", Terms)),
        December("Buy Two, Get One FREE Hot Chocolate Mug", "November 27 - January 3", new(2026, 11, 27), NewYear,
            Redeem("Buy Two, Get One FREE Hot Chocolate Mug", "Offer valid with the purchase of three (3) Hot Chocolate Mugs. " + Terms)),

        November("Earn 2 FREE Bring-A-Friend Tickets", null, new(2026, 11, 1), NewYear,
            "Visit twice between November 1 and November 22 to receive 2 FREE Bring-A-Friend Tickets, valid December 5 through January 3."),
        November("BOGO 50% Off Second Night at Carowinds Camp Wilderness", "Book by November 30", new(2026, 11, 1), new(2026, 11, 30),
            "New Reservations. BOGO 50% Off Second Night when you stay at Carowinds Camp Wilderness from October 31 to April 25. Promo code NOVPASS."),
        November("BOGO 50% Off Soft Pretzel", "November 1 - November 30", new(2026, 11, 1), new(2026, 11, 30), Redeem("BOGO 50% Off Soft Pretzel", Terms)),
        November("BOGO 50% Off Churro", "November 1 - November 30", new(2026, 11, 1), new(2026, 11, 30), Redeem("BOGO 50% Off Churro", Terms)),
        November("Save 20% When You Spend $50+ On Retail", "November 1 - November 30", new(2026, 11, 1), new(2026, 11, 30), Redeem("Save 20% When You Spend $50+ On Retail", Terms)),
        November("20% Off Game Play", "November 1 - November 30", new(2026, 11, 1), new(2026, 11, 30), Redeem("20% Off Game Play", Terms)),
        November("Buy Two, Get One FREE Hot Chocolate Mug", "November 27 - January 3", new(2026, 11, 27), NewYear, Redeem("Buy Two, Get One FREE Hot Chocolate Mug", Terms)),

        Perk("Season Passholder & Member Appreciation Weekend", "September 25\u201327", 9, "Appreciation Weekend", Dec31, new(2026, 9, 25), new(2026, 9, 27),
            "Free Bring-A-Friend Tickets: valid for one-time use on one Season Pass Appreciation Day only, September 25, 26, or 27.\n"
            + "15% discount on Fried Oreos, 25% for Prestige.\n25% off cake slices w/ purchase of an entr\u00E9e at Leonardo\u2019s Hometown Italian Food or Harmony Hall.\n"
            + "20% off Color Changing Cups.\nBuy One Get One Free Sling Shot Experience.\n"
            + "Kids Games: Spend $15 and get 1 extra token. Spend $25 and get 2 extra tokens. Spend $75 and get 4 extra tokens.\n"
            + "Spend $25 at State Street Emporium and receive one (1) free play at the Prize Wheel.\n"
            + "Early Ride Time on select attractions 30 minutes before the park opens."),
    ];

    /// <summary>The recorded offers, and those of <paramref name="known"/> this computer didn't record itself around their time.</summary>
    internal static RecordedOffers AddTo(RecordedOffers recorded, IReadOnlyList<RecordedOffer> known) => recorded with
    {
        Items = [.. recorded.Items, .. known.Where(offer => !recorded.Items.Any(own => IsSame(own, offer)))],
    };

    /// <summary>The same name and month; for a deal, which has no month, seen by its end and not long before. Next year's deal of the same name is another one.</summary>
    private static bool IsSame(RecordedOffer own, RecordedOffer known) =>
        string.Equals(own.Title.Trim(), known.Title, StringComparison.OrdinalIgnoreCase) && own.Month == known.Month
        && (known.Month is not null || own.WasSeenBetween((known.OfficialStart ?? ParkHoursChange.EasternDate(known.FirstSeenAt)).AddDays(-30), known.OfficialEnd!.Value));

    private static string Redeem(string title, string ending) =>
        $"Passholders and members can redeem one (1) {title} by scanning your season pass or membership at any participating location. {ending}";

    private static RecordedOffer December(string title, string dates, DateOnly start, DateOnly end, string text) => Perk(title, dates, 12, "December Perks", Dec31, start, end, text);

    private static RecordedOffer November(string title, string? dates, DateOnly start, DateOnly end, string text) => Perk(title, dates, 11, "November Perks", Nov21, start, end, text);

    private static RecordedOffer Perk(string title, string? dates, int month, string group, DateTimeOffset saved, DateOnly start, DateOnly end, string text) =>
        new(title, saved, saved, false)
        {
            Key = $"known:2026-{month:00}:{title}",
            Group = group,
            Month = new DateOnly(2026, month, 1),
            IsFromApplication = true,
            OfficialStart = start,
            OfficialEnd = end,
            Fields = dates is null ? [new("Name", title), new("Description", text)] : [new("Name", title), new("Dates", dates, true), new("Description", text)],
        };

    private static RecordedOffer Deal(string key, string title, DateTimeOffset saved, DateOnly? start, DateOnly end, params PublishedOfferField[] fields) =>
        new(title, saved, saved, false)
        {
            Key = $"known:2026:{key}",
            IsFromApplication = true,
            OfficialStart = start,
            OfficialEnd = end,
            Fields = [new("Name", title), .. fields],
        };
}
