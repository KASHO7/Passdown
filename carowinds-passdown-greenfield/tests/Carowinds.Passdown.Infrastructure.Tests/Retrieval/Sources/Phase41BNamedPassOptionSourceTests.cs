using System.Net;
using Carowinds.Passdown.Application.Catalog;
using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Catalog;
using Carowinds.Passdown.Domain.Retrieval;
using Carowinds.Passdown.Infrastructure.Retrieval.Http;
using Carowinds.Passdown.Infrastructure.Retrieval.Sources;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;

namespace Carowinds.Passdown.Infrastructure.Tests.Retrieval.Sources;

/// <summary>
/// Phase 41B (docs/phase41b-season-pass-named-options.md): the official combined Memberships &amp;
/// Season Passes page as published in December 2026, where each tier card's one-time option is titled
/// with the tier's own pass name ("Silver Pass", "Gold Pass", "Prestige Pass") instead of "Season Pass",
/// the cards are ordered Gold, Prestige, Silver, and the Silver Pass carries a "FREE UPGRADE TO GOLD"
/// promotion that checks out with a Gold Pass keyword. Fixtures are sanitized, built from one saved
/// official page by <c>tools/research/memberships-season-passes/build_named_pass_fixtures.py</c>; the
/// amounts asserted are the fixture's captured values, never production constants. No network access.
/// </summary>
public class Phase41BNamedPassOptionSourceTests
{
    private static readonly DateTimeOffset SampleUtcNow = new(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);

    private static readonly PassOffer SilverPass = PassOffer.SeasonPass("Silver", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer GoldPass = PassOffer.SeasonPass("Gold", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer PrestigePass = PassOffer.SeasonPass("Prestige", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer SilverRenewal = PassOffer.SeasonPass("Silver", PassPriceType.Renewal, 2027);
    private static readonly PassOffer GoldRenewal = PassOffer.SeasonPass("Gold", PassPriceType.Renewal, 2027);
    private static readonly PassOffer PrestigeRenewal = PassOffer.SeasonPass("Prestige", PassPriceType.Renewal, 2027);
    private static readonly PassOffer SilverMembership = PassOffer.Membership("Silver", PassPriceType.MonthlyRate);
    private static readonly PassOffer GoldMembership = PassOffer.Membership("Gold", PassPriceType.MonthlyRate);
    private static readonly PassOffer PrestigeMembership = PassOffer.Membership("Prestige", PassPriceType.MonthlyRate);
    private static readonly PassOffer GoldInitiation = PassOffer.Membership("Gold", PassPriceType.InitiationFee);
    private static readonly PassOffer PrestigeInitiation = PassOffer.Membership("Prestige", PassPriceType.InitiationFee);

    private static string Key(PassOffer offer) => offer.ToKey().ToString();

    private static async Task<SourceResult<CatalogPayload>> RetrieveAsync(
        string fixture, HttpStatusCode status = HttpStatusCode.OK, Func<string, RetrievalHttpResponse>? checkout = null) =>
        (await RetrieveWithClientAsync(fixture, status, checkout)).Result;

    private static async Task<(SourceResult<CatalogPayload> Result, SeasonPassFakeHttpClient Http)> RetrieveWithClientAsync(
        string fixture, HttpStatusCode status = HttpStatusCode.OK, Func<string, RetrievalHttpResponse>? checkout = null)
    {
        var http = new SeasonPassFakeHttpClient(
            new RetrievalHttpResponse(status, "text/html", FixtureFile.ReadText("memberships-and-season-passes/" + fixture)), checkout);
        var source = new SeasonPassCatalogSource(http, new FakeClock(SampleUtcNow));
        return (await source.RetrieveAsync(new RetrievalRequest("season-passes.official", SourceCategory.SeasonPasses), CancellationToken.None), http);
    }

    /// <summary>The December checkout answers, with the Gold keyword's answer replaced.</summary>
    private static Func<string, RetrievalHttpResponse> GoldCheckout(Func<RetrievalHttpResponse> gold) =>
        keyword => keyword == "WinterGoldSP2027" ? gold() : SeasonPassFakeHttpClient.OfficialCheckout(keyword);

    private static ObservedProduct Product(SourceResult<CatalogPayload> result, PassOffer offer) =>
        Assert.Single(result.Payload!.Products, p => p.Key.ToString() == Key(offer));

    private static void Absent(SourceResult<CatalogPayload> result, PassOffer offer) =>
        Assert.DoesNotContain(result.Payload!.Products, p => p.Key.ToString() == Key(offer));

    // ---- combined page structure ----------------------------------------------------------------

    [Fact]
    public async Task CombinedPage_IsVerified_WithEveryPassAndMembershipOfferExactlyOnce()
    {
        var result = await RetrieveAsync("named-pass-page.html");

        Assert.Equal(RetrievalStatus.Verified, result.Evidence.Status);
        Assert.Equal(new Uri("https://www.sixflags.com/carowinds/memberships-and-season-passes"), result.Evidence.SourceUrl);
        var keys = result.Payload!.Products.Select(p => p.Key.ToString()).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.Equal(
            new[] { SilverPass, GoldPass, PrestigePass, GoldRenewal, PrestigeRenewal, SilverMembership, GoldMembership, PrestigeMembership, GoldInitiation, PrestigeInitiation }
                .Select(Key).Order(),
            keys.Order());
        Assert.Empty(result.Payload.UnconfirmedProductKeys);
        Assert.StartsWith("Verified 3 Season Passes, 2 renewal offers, 2 Memberships (1 not available).", result.Evidence.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CombinedPage_KeepsTheEstablishedPassIdentities_SoHistoryOverridesAndSelectionsContinue()
    {
        var result = await RetrieveAsync("named-pass-page.html");

        // The same deterministic keys the Phase 25 "Season Pass" titled page produced.
        Assert.Equal("Prestige Season Pass — 2027", Product(result, PrestigePass).DisplayName);
        Assert.Equal("Gold Season Pass — 2027", Product(result, GoldPass).DisplayName);
        Assert.Equal("Silver Season Pass — 2027", Product(result, SilverPass).DisplayName);
        Assert.Equal("SeasonPasses:pass-offer:carowinds|prestige|season-pass|new-purchase|2027", Key(PrestigePass));
    }

    // ---- Prestige retrieval / renewal vs new purchase ----------------------------------------------

    [Fact]
    public async Task PrestigePass_IsItsNewPurchaseAnnualPrice_WithTheRenewalAsASeparateOffer()
    {
        var result = await RetrieveAsync("named-pass-page.html");

        var prestige = Product(result, PrestigePass);
        Assert.Equal(249m, prestige.CurrentPriceAmount);
        Assert.Equal("$249", prestige.CurrentDisplayPrice);
        Assert.Null(prestige.ComparisonPriceAmount);

        var renewal = Product(result, PrestigeRenewal);
        Assert.Equal(239m, renewal.CurrentPriceAmount);
        Assert.Equal("Prestige Season Pass Renewal — 2027", renewal.DisplayName);
        Assert.NotEqual(renewal.Key, prestige.Key);
    }

    [Fact]
    public async Task GoldRenewal_ComesFromTheOfficialCheckout_WhenThePageShowsOnlyASavingsLine()
    {
        var result = await RetrieveAsync("named-pass-page.html");

        var renewal = Product(result, GoldRenewal); // "Save $14" on the page is a savings line, not a renewal price
        Assert.Equal(95m, renewal.CurrentPriceAmount);
        Assert.Equal("$95", renewal.CurrentDisplayPrice);
        Assert.Equal("Gold Season Pass Renewal — 2027", renewal.DisplayName);
        Assert.Equal(95m, Product(result, GoldPass).CurrentPriceAmount); // new purchase untouched
        Absent(result, SilverRenewal);
    }

    [Fact]
    public async Task OnlyTheVerifiedPassesOwnKeywordsAreChecked_OnceEach_NeverTheSilverPromotionsGoldKeyword()
    {
        var (_, http) = await RetrieveWithClientAsync("named-pass-page.html");

        Assert.Equal(new Uri("https://www.sixflags.com/carowinds/memberships-and-season-passes"), http.RequestedUris[0]);
        Assert.Equal(["WinterGoldSP2027", "WinterPrestigeSP2027"], http.CheckoutKeywords);
        Assert.Equal(3, http.RequestedUris.Count);
        Assert.All(http.RequestedUris.Skip(1), uri => Assert.Equal("ecomm.api.cf.accessoticketing.com", uri.Host));
    }

    [Fact]
    public async Task ARenewalPriceChangeAtTheCheckout_IsRead()
    {
        var result = await RetrieveAsync("named-pass-page.html", checkout: GoldCheckout(() => SeasonPassFakeHttpClient.Checkout("gold-renewal-changed.json")));

        Assert.Equal(99m, Product(result, GoldRenewal).CurrentPriceAmount);
        Assert.Equal(95m, Product(result, GoldPass).CurrentPriceAmount);
        Assert.Empty(result.Payload!.UnconfirmedProductKeys);
    }

    [Fact]
    public async Task ACheckoutSellingNoRenewal_AddsNone()
    {
        var result = await RetrieveAsync("named-pass-page.html", checkout: GoldCheckout(() => SeasonPassFakeHttpClient.Checkout("gold-no-renewal.json")));

        Absent(result, GoldRenewal);
        Assert.Empty(result.Payload!.UnconfirmedProductKeys);
    }

    [Theory]
    [InlineData("gold-new-price-mismatch.json")]
    [InlineData("gold-ambiguous-renewal.json")]
    public async Task ACheckoutThatDisagreesWithThePage_KeepsTheLastVerifiedRenewal(string checkoutFixture)
    {
        var result = await RetrieveAsync("named-pass-page.html", checkout: GoldCheckout(() => SeasonPassFakeHttpClient.Checkout(checkoutFixture)));

        Absent(result, GoldRenewal);
        Assert.Contains(GoldRenewal.ToKey(), result.Payload!.UnconfirmedProductKeys);
        Assert.StartsWith("Partially verified", result.Evidence.Detail, StringComparison.Ordinal);
        Assert.Equal(95m, Product(result, GoldPass).CurrentPriceAmount);
        Assert.Equal(239m, Product(result, PrestigeRenewal).CurrentPriceAmount);
    }

    [Fact]
    public async Task APageRenewalTheCheckoutContradicts_IsNotTrusted()
    {
        var result = await RetrieveAsync("named-pass-page.html", checkout: keyword => keyword == "WinterPrestigeSP2027"
            ? SeasonPassFakeHttpClient.SyntheticCheckout(keyword, "2027 Prestige Pass", 249m, 229m)
            : SeasonPassFakeHttpClient.OfficialCheckout(keyword));

        Absent(result, PrestigeRenewal);
        Assert.Contains(PrestigeRenewal.ToKey(), result.Payload!.UnconfirmedProductKeys);
        Assert.Equal(249m, Product(result, PrestigePass).CurrentPriceAmount);
    }

    [Theory]
    [InlineData("no-packages.json")]
    [InlineData("truncated.json")]
    [InlineData("gold-wrong-year.json")]
    [InlineData("http-500")]
    [InlineData("throws")]
    public async Task AnUnavailableCheckout_KeepsTheLastVerifiedRenewal_WithoutFailingOrDowngradingTheSource(string answer)
    {
        Func<string, RetrievalHttpResponse> checkout = answer switch
        {
            "http-500" => GoldCheckout(() => new RetrievalHttpResponse(HttpStatusCode.InternalServerError, "text/plain", "error")),
            "throws" => GoldCheckout(() => throw new HttpRequestException("Connection reset")),
            _ => GoldCheckout(() => SeasonPassFakeHttpClient.Checkout(answer)),
        };

        var result = await RetrieveAsync("named-pass-page.html", checkout: checkout);

        Assert.Equal(RetrievalStatus.Verified, result.Evidence.Status);
        Absent(result, GoldRenewal);
        Assert.Equal([GoldRenewal.ToKey()], result.Payload!.UnconfirmedProductKeys);
        Assert.StartsWith("Verified 3 Season Passes, 1 renewal offer", result.Evidence.Detail, StringComparison.Ordinal);
        Assert.Contains("Renewal prices could not be checked at the official checkout", result.Evidence.Detail, StringComparison.Ordinal);
        Assert.Equal(239m, Product(result, PrestigeRenewal).CurrentPriceAmount); // the page's own line still stands
        Assert.Equal(95m, Product(result, GoldPass).CurrentPriceAmount);
    }

    [Fact]
    public async Task APageThatCannotBeRead_SendsNoCheckoutRequest()
    {
        var (result, http) = await RetrieveWithClientAsync("named-pass-page.html", HttpStatusCode.ServiceUnavailable);

        Assert.Equal(RetrievalStatus.Error, result.Evidence.Status);
        Assert.Empty(http.CheckoutKeywords);
    }

    // ---- Silver/Gold same-price promotion ----------------------------------------------------------

    [Fact]
    public async Task SilverAndGold_AreSeparateProducts_EvenAtTheSamePromotionalPrice()
    {
        var result = await RetrieveAsync("named-pass-page.html");

        var silver = Product(result, SilverPass);
        var gold = Product(result, GoldPass);
        Assert.Equal(95m, silver.CurrentPriceAmount);
        Assert.Equal(95m, gold.CurrentPriceAmount);
        Assert.Equal(109m, silver.ComparisonPriceAmount);
        Assert.Equal(109m, gold.ComparisonPriceAmount);
        Assert.NotEqual(silver.Key, gold.Key);
        Assert.Single(result.Payload!.Products, p => p.Key.ToString() == Key(GoldPass)); // the upgrade never adds a second Gold row
    }

    [Fact]
    public async Task SilverUpgradePromotion_IsRecordedAsADiagnostic_NotAsAProductOrPrice()
    {
        var result = await RetrieveAsync("named-pass-page.html");

        Assert.Equal(10, result.Payload!.Products.Count);
        Assert.Null(Product(result, SilverPass).PriceQualifier);
        Assert.Contains("FREE UPGRADE TO GOLD", result.Evidence.TechnicalDetail, StringComparison.Ordinal);
        Assert.Contains("recorded only as the Silver pass", result.Evidence.TechnicalDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APassOptionNamingAnotherTier_IsNeverReadAsEitherTiersPrice_AndKeepsItsLastVerifiedValue()
    {
        var result = await RetrieveAsync("named-pass-mismatched-tier-page.html");

        Assert.Equal(RetrievalStatus.Verified, result.Evidence.Status);
        Assert.Equal(95m, Product(result, GoldPass).CurrentPriceAmount); // from the Gold card only
        Absent(result, SilverPass);
        Assert.Contains(SilverPass.ToKey(), result.Payload!.UnconfirmedProductKeys);
        Assert.StartsWith("Partially verified", result.Evidence.Detail, StringComparison.Ordinal);
    }

    // ---- membership vs annual pass -------------------------------------------------------------------

    [Fact]
    public async Task Memberships_AreMonthlyRatesWithSeparateInitiationFees_NeverAnnualPassPrices()
    {
        var result = await RetrieveAsync("named-pass-page.html");

        var gold = Product(result, GoldMembership);
        Assert.Equal(8m, gold.CurrentPriceAmount);
        Assert.Equal("$8/mo", gold.CurrentDisplayPrice);
        Assert.Equal(20m, Product(result, PrestigeMembership).CurrentPriceAmount);
        Assert.Equal(20m, Product(result, GoldInitiation).CurrentPriceAmount);
        Assert.Equal(20m, Product(result, PrestigeInitiation).CurrentPriceAmount);
        Assert.Null(Product(result, SilverMembership).CurrentPriceAmount);

        Assert.All(new[] { SilverPass, GoldPass, PrestigePass }, pass => Assert.NotEqual(8m, Product(result, pass).CurrentPriceAmount));
        Assert.All(new[] { SilverPass, GoldPass, PrestigePass }, pass => Assert.NotEqual(20m, Product(result, pass).CurrentPriceAmount));
    }

    [Fact]
    public async Task APassShownAsAMonthlyAmount_IsNeverAnAnnualPrice()
    {
        var result = await RetrieveAsync("named-pass-shown-monthly-page.html");

        Absent(result, PrestigePass);
        Absent(result, PrestigeRenewal);
        Assert.Contains(PrestigePass.ToKey(), result.Payload!.UnconfirmedProductKeys);
        Assert.Equal(20m, Product(result, PrestigeMembership).CurrentPriceAmount);
    }

    // ---- price changes / missing products / unrecognized options / unavailable source -------------

    [Fact]
    public async Task APriceChange_IsReadFromTheChangedPage()
    {
        var result = await RetrieveAsync("named-pass-price-change-page.html");

        Assert.Equal(259m, Product(result, PrestigePass).CurrentPriceAmount);
        Assert.Equal(239m, Product(result, PrestigeRenewal).CurrentPriceAmount);
    }

    [Fact]
    public async Task ATierNoLongerPublished_IsSimplyNotObserved_WhileTheOtherTiersVerify()
    {
        var result = await RetrieveAsync("named-pass-missing-prestige-page.html");

        Assert.Equal(RetrievalStatus.Verified, result.Evidence.Status);
        Absent(result, PrestigePass);
        Absent(result, PrestigeMembership);
        Assert.Empty(result.Payload!.UnconfirmedProductKeys);
        Assert.Equal(95m, Product(result, GoldPass).CurrentPriceAmount);
    }

    [Fact]
    public async Task AnUnrecognizedPassOption_KeepsThatTiersPassAsLastKnownGood_InsteadOfLettingItGoMissing()
    {
        var result = await RetrieveAsync("named-pass-unrecognized-option-page.html");

        Assert.Equal(RetrievalStatus.Verified, result.Evidence.Status);
        Absent(result, PrestigePass);
        Assert.Contains(PrestigePass.ToKey(), result.Payload!.UnconfirmedProductKeys);
        Assert.Contains(PrestigeRenewal.ToKey(), result.Payload.UnconfirmedProductKeys);
        Assert.Equal(20m, Product(result, PrestigeMembership).CurrentPriceAmount); // the recognized Membership still verifies
        Assert.DoesNotContain(PrestigeMembership.ToKey(), result.Payload.UnconfirmedProductKeys);
        Assert.StartsWith("Partially verified", result.Evidence.Detail, StringComparison.Ordinal);
        Assert.Contains("Prestige All-Access Bundle", result.Evidence.TechnicalDetail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task AnUnavailableSource_IsAnErrorWithoutAPayload(HttpStatusCode status)
    {
        var result = await RetrieveAsync("named-pass-page.html", status);

        Assert.Equal(RetrievalStatus.Error, result.Evidence.Status);
        Assert.Null(result.Payload);
    }
}
