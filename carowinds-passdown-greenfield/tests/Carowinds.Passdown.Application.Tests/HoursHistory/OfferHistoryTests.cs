using Carowinds.Passdown.Application.HoursHistory;
using Carowinds.Passdown.Application.Seasons;
using Carowinds.Passdown.Application.Tests.TestSupport;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Promotions;
using Carowinds.Passdown.Domain.Retrieval;

namespace Carowinds.Passdown.Application.Tests.HoursHistory;

/// <summary>RC.19 Stage 6 (spec §9.3, §11, §14.5): deals are kept for good with their earlier prices and wordings, and only a check that could tell ends one.</summary>
public class OfferHistoryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 21, 15, 0, 0, TimeSpan.Zero);
    private static readonly Uri Offers = new("https://www.sixflags.com/carowinds/special-offers");
    private static readonly Uri Campaign = new("https://www.sixflags.com/carowinds/synthetic-campaign");
    private static readonly DateOnly Today = new(2027, 3, 1);

    private static OfficialPromotion Deal(string price, DateTimeOffset at, string id = "offer:mug", string title = "Synthetic Mug Monday", Uri? page = null, params string[] terms) => new()
    {
        PromotionId = id, Title = title, AdvertisedPriceText = price, Terms = terms, PrimarySourceUrl = page ?? Offers, SourceUrls = [page ?? Offers], FirstSeenAt = at, LastVerifiedAt = at,
    };

    private static OfficialDealsDocument Check(OfficialDealsDocument document, int day, params OfficialPromotion[] deals) => Check(document, day, new OfficialDealsObservation(deals));

    private static OfficialDealsDocument Check(OfficialDealsDocument document, int day, OfficialDealsObservation observation) =>
        document.Merge(observation, T0.AddDays(day), day == 0 ? null : T0.AddDays(day - 1));

    private static OfficialPromotion Other(int day) => Deal("$5", T0.AddDays(day), "offer:other", "Synthetic Other");

    private static OfficialPromotion Mug(OfficialDealsDocument document) => document.Promotions.Single(d => d.PromotionId == "offer:mug");

    [Fact]
    public void AChangedPriceOrWording_KeepsTheEarlierOne_WithItsTimes()
    {
        var document = Check(OfficialDealsDocument.Empty, 0, Deal("$20", T0, terms: "Mondays only."));
        document = Check(document, 1, Deal("$20", T0.AddDays(1), terms: " Mondays  only. "));
        Assert.Empty(Mug(document).PreviousVersions); // spacing is no change

        document = Check(document, 2, Deal("$25", T0.AddDays(2), terms: "Mondays only."));
        document = Check(document, 3, Deal("$25", T0.AddDays(3), terms: "Mondays and Tuesdays."));
        document = OfficialSeasonJson.TryDeserialize<OfficialDealsDocument>(OfficialSeasonJson.Serialize(document))!;

        var mug = Mug(document);
        Assert.Equal((T0, T0.AddDays(3), T0.AddDays(3)), (mug.FirstSeenAt, mug.LastVerifiedAt, mug.TermsFirstSeenAt!.Value));
        Assert.Equal([("$20", T0, T0.AddDays(1)), ("$25", T0.AddDays(2), T0.AddDays(2))], mug.PreviousVersions.Select(v => (v.Offer.AdvertisedPriceText!, v.FirstSeenAt!.Value, v.LastVerifiedAt)));
        Assert.All(mug.PreviousVersions, v => Assert.Empty(v.Offer.PreviousVersions));
    }

    [Fact]
    public void ADealFromBeforeThisVersion_GetsNoInventedTimes()
    {
        var old = new OfficialDealsDocument([Deal("$20", T0), Deal("$9", T0.AddDays(-40), "offer:ended", "Synthetic Ended")]);

        var document = Check(old, 1, Deal("$25", T0.AddDays(1)));

        Assert.Null(Assert.Single(Mug(document).PreviousVersions).FirstSeenAt);
        Assert.Null(document.Promotions.Single(d => d.PromotionId == "offer:ended").NoLongerListedSince); // it had ended before; when is not known
    }

    [Fact]
    public void AMissingDeal_EndsOnce_AndItsPauseIsKeptWhenItReturns()
    {
        var document = Check(OfficialDealsDocument.Empty, 0, Deal("$20", T0), Other(0));
        document = Check(document, 1, Other(1));
        document = Check(document, 2, Other(2));
        Assert.Equal((T0, T0.AddDays(1)), (Mug(document).LastVerifiedAt, Mug(document).NoLongerListedSince!.Value));

        document = Check(document, 3, Deal("$20", T0.AddDays(3)), Other(3));
        Assert.Null(Mug(document).NoLongerListedSince);
        Assert.Equal(new OfficialListingGap(T0, T0.AddDays(1), T0.AddDays(3)), Assert.Single(Mug(document).ListingGaps));
        Assert.Empty(Mug(document).PreviousVersions);
    }

    [Fact]
    public void AnEmptyIncompleteOrPartlyReadCheck_EndsNothing()
    {
        var start = Check(OfficialDealsDocument.Empty, 0, Deal("$20", T0, page: Campaign), Other(0));

        OfficialDealsObservation[] checks =
        [
            new([]),
            new([Other(1)]) { IsComplete = false },
            new([Other(1)]) { UnreadableOfferIds = ["offer:mug"] },
            new([Other(1)]) { UnreachablePageUrls = [Campaign] },
        ];

        Assert.All(checks, check =>
        {
            var mug = Mug(Check(start, 1, check));
            Assert.Null(mug.NoLongerListedSince);
            Assert.True(mug.LastCheckUnreadable);
            Assert.Equal(T0, mug.LastVerifiedAt);
        });
    }

    [Fact]
    public void APartialReading_ConfirmsButDoesNotReplaceTheFullerDetails()
    {
        var start = Check(OfficialDealsDocument.Empty, 0, Deal("$20", T0, terms: "Mondays only."));

        var same = Mug(Check(start, 1, Deal("$20", T0.AddDays(1)) with { IsPartialReading = true }));
        Assert.Equal(["Mondays only."], same.Terms);
        Assert.Equal(T0.AddDays(1), same.LastVerifiedAt);
        Assert.Empty(same.PreviousVersions);

        var changed = Mug(Check(start, 1, Deal("$25", T0.AddDays(1)) with { IsPartialReading = true }));
        Assert.Equal("$20", Assert.Single(changed.PreviousVersions).Offer.AdvertisedPriceText);
    }

    [Fact]
    public void NothingIsEverDropped_AndProductsStillListsOnlyRecentlyEndedDeals()
    {
        var document = Check(OfficialDealsDocument.Empty, 0, Deal("$20", T0), Other(0));
        document = document.Merge(new OfficialDealsObservation([Other(3650)]), T0.AddDays(3650), T0.AddDays(3649));

        Assert.Equal("$20", Mug(document).AdvertisedPriceText);
        Assert.Empty(OfficialDealsService.Group(document, OfficialDocumentStatus.NotChecked, Today.AddYears(10), T0.AddDays(3650)).Expired);
    }

    // ------------------------------------------------------------------ search

    [Theory]
    [InlineData("Nov 2026", "2026-11-01", "2026-11-30")]
    [InlineData("november", "2026-11-01", "2026-11-30")]
    [InlineData("February", "2027-02-01", "2027-02-28")]
    [InlineData("2026", "2026-01-01", "2026-12-31")]
    [InlineData("11/22/2026", "2026-11-22", "2026-11-22")]
    public void DatesMonthsAndYears_ArePeriods(string text, string from, string to)
    {
        var query = HistoryQuery.Parse(text, Today);
        Assert.Equal((DateOnly.Parse(from), DateOnly.Parse(to)), (query.From!.Value, query.To!.Value));
        Assert.Empty(query.Words);
    }

    private static async Task<RecordedOffers> Recorded(OfficialDealsDocument document)
    {
        var documents = new InMemoryOfficialReferenceDocumentRepository();
        await documents.SaveSuccessAsync(OfficialReferenceDocumentIds.Deals,
            new SourceEvidence("Deals", Offers, T0.AddDays(3), RetrievalStatus.Verified, "Synthetic.", RetrievalStrategy.Html, null, null, null), OfficialSeasonJson.Serialize(document));
        return await new OfficialHistoryLookup(null!, documents, new FakeClock(T0.AddDays(3))).GetOffersAsync(RecordedOfferKind.Deals);
    }

    private static IEnumerable<string> Titles(RecordedOffers offers, string text) =>
        OfficialHistoryLookup.Find(offers, HistoryQuery.Parse(text, Today), RecordedOfferKind.Deals).Items.Select(i => i.Title);

    [Fact]
    public async Task Search_FindsNamesEarlierPricesWordsAndDates_AndSkipsAPause()
    {
        var document = Check(OfficialDealsDocument.Empty, 0, Deal("$20", T0, terms: "Valid Mondays only."), Other(0));
        document = Check(document, 1, Other(1));
        document = Check(document, 3, Deal("$25", T0.AddDays(3)), Other(3));
        var offers = await Recorded(document);

        Assert.Equal(["Synthetic Mug Monday"], Titles(offers, "monday mug"));
        Assert.Equal(["Synthetic Mug Monday"], Titles(offers, "$20"));
        Assert.Equal(["Synthetic Mug Monday"], Titles(offers, "valid mondays"));
        Assert.Equal(KnownOffers.Deals.Select(d => d.Title).Append("Synthetic Mug Monday").Append("Synthetic Other").Order(), Titles(offers, "").Order());
        string[] blackFriday = ["2027 Silver Pass Bundle", "Black Friday Deal", "Resorts Black Friday Deal"];
        Assert.Equal([.. blackFriday, "Synthetic Mug Monday", "Synthetic Other"], Titles(offers, "Nov 2026").Order(StringComparer.Ordinal));
        Assert.Equal([.. blackFriday, "Synthetic Other"], Titles(offers, "11/22/2026").Order(StringComparer.Ordinal)); // the mug was gone that day
        Assert.Empty(Titles(offers, "Oct 2026"));
    }

    [Fact]
    public async Task ADealThisComputerRecordedItself_TakesThePlaceOfTheKnownOne_ButNotNextYears()
    {
        async Task<IReadOnlyList<RecordedOffer>> BlackFriday(DateTimeOffset seen) =>
            (await Recorded(new OfficialDealsDocument([Deal("$69", seen, "own", "Black Friday Deal")]))).Items.Where(d => d.Title == "Black Friday Deal").ToList();

        Assert.False(Assert.Single(await BlackFriday(new(2026, 11, 22, 15, 0, 0, TimeSpan.Zero))).IsFromApplication);
        Assert.Equal(2, (await BlackFriday(new(2027, 11, 22, 15, 0, 0, TimeSpan.Zero))).Count);
    }

    [Fact]
    public void KnownPerks_AreListedOnTheirOfficialDates()
    {
        var all = new RecordedOffers(KnownOffers.Perks, null);
        IEnumerable<string> On(int month, int day) => OfficialHistoryLookup.Find(all, new HistoryQuery("", [], new(2026, month, day), new(2026, month, day)), RecordedOfferKind.PassPerks).Items.Select(p => p.Title);

        Assert.Equal(["Season Passholder & Member Appreciation Weekend"], On(9, 26));
        Assert.Empty(On(9, 28));
        Assert.Contains("BOGO 50% Off Churro", On(11, 5));
        Assert.DoesNotContain("BOGO 50% Off Churro", On(12, 1));
        Assert.Contains("FREE Bring-A-Friend Perk", On(12, 24));
        Assert.Equal(KnownOffers.Perks.Count + KnownOffers.Deals.Count, KnownOffers.Perks.Concat(KnownOffers.Deals).Select(o => o.Key).Distinct().Count());
    }

    [Fact]
    public async Task AnUnreadableRecord_IsNotNothing()
    {
        var documents = new InMemoryOfficialReferenceDocumentRepository();
        await documents.SaveSuccessAsync(OfficialReferenceDocumentIds.Deals, new SourceEvidence("Deals", Offers, T0, RetrievalStatus.Verified, "Synthetic.", RetrievalStrategy.Html, null, null, null), "{ damaged");

        var offers = await new OfficialHistoryLookup(null!, documents, new FakeClock(T0)).GetOffersAsync(RecordedOfferKind.Deals);

        Assert.True(offers.HasUnreadable);
        Assert.Null(offers.RecordedSince);
    }

    [Fact]
    public async Task TicketsSoldEveryDay_AreNoDeals_UnlessSomethingIsSpecial_AndAreFoundByName()
    {
        var friend = Deal("$40", T0, "offer:friend", "Bring-A-Friend Ticket") with { RegularPriceAmount = 80m, SavingsText = "Save up to $40" };
        var park = Deal("$45", T0, "offer:park", "Park Ticket");
        var documents = new InMemoryOfficialReferenceDocumentRepository();
        var lookup = new OfficialHistoryLookup(null!, documents, new FakeClock(T0));
        async Task<IEnumerable<string>> Listed(string search, params OfficialPromotion[] deals)
        {
            await documents.SaveSuccessAsync(OfficialReferenceDocumentIds.Deals, new SourceEvidence("Deals", Offers, T0, RetrievalStatus.Verified, "Synthetic.", RetrievalStrategy.Html, null, null, null),
                OfficialSeasonJson.Serialize(new OfficialDealsDocument(deals)));
            return OfficialHistoryLookup.Find(await lookup.GetOffersAsync(RecordedOfferKind.Deals), HistoryQuery.Parse(search, Today), RecordedOfferKind.Deals).Items.Where(d => !d.IsFromApplication).Select(d => d.Title);
        }

        Assert.Equal(["Synthetic Other"], await Listed("", friend, park, Other(0)));
        Assert.Equal(["Synthetic Other"], await Listed("Nov 2026", friend, park, Other(0)));
        Assert.Equal(["Synthetic Other"], (await lookup.GetDealsSeenAsync(new DateOnly(2026, 11, 21))).Items.Where(d => !d.IsFromApplication).Select(d => d.Title));
        Assert.Equal(["Bring-A-Friend Ticket"], await Listed("bring-a-friend", friend, park, Other(0)));

        Assert.Equal(["Park Ticket"], await Listed("", friend, park with { SavingsText = "Save $20" }));
        Assert.Equal(["Bring-A-Friend Ticket"], await Listed("", park, friend with { Highlight = "Synthetic weekend special" }));
        Assert.Equal(["Park Ticket"], await Listed("", friend, park with { PreviousVersions = [new(T0, T0, park with { SavingsText = "Save $20" })] }));
        Assert.Equal(["Synthetic Friend Duo"], await Listed("", park, friend with { Title = "Synthetic Friend Duo" }));
    }
}
