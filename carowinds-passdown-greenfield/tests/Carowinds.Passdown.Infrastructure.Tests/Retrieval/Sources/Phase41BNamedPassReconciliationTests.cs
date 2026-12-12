using System.Net;
using Carowinds.Passdown.Application.Catalog;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.Refresh;
using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Catalog;
using Carowinds.Passdown.Domain.Retrieval;
using Carowinds.Passdown.Infrastructure.Retrieval.Http;
using Carowinds.Passdown.Infrastructure.Retrieval.Sources;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Infrastructure.Tests.Storage.Repositories;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;

namespace Carowinds.Passdown.Infrastructure.Tests.Retrieval.Sources;

/// <summary>
/// Phase 41B against real SQLite, through the real adapter, registration and reconciliation: an install
/// that verified the Phase 25 page ("Season Pass" option titles) and then checks the December 2026 page
/// ("Gold Pass"/"Prestige Pass" titles). Before the fix every successful check of the new page verified
/// only the Memberships, so the Season Passes were counted missing and retired after two checks — the
/// Prestige Pass disappearing from the full Passdown. Proves the passes continue under their existing
/// identities and history, a pass retired by the defect comes back, partial and failed checks keep
/// last-known-good values, and genuine absence still follows the normal two-check rule.
/// </summary>
public class Phase41BNamedPassReconciliationTests : IDisposable
{
    private const string SourceName = "Carowinds Season Passes";
    private const string LegacyPrestigeKey = "SeasonPasses:id:5de73366-26f8-4c9d-8983-407dc10132ea";

    private static readonly DateTimeOffset Day1 = new(2026, 10, 22, 14, 0, 0, TimeSpan.Zero);

    private static readonly PassOffer GoldPass = PassOffer.SeasonPass("Gold", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer PrestigePass = PassOffer.SeasonPass("Prestige", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer SilverPass = PassOffer.SeasonPass("Silver", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer GoldRenewal = PassOffer.SeasonPass("Gold", PassPriceType.Renewal, 2027);
    private static readonly PassOffer PrestigeRenewal = PassOffer.SeasonPass("Prestige", PassPriceType.Renewal, 2027);
    private static readonly PassOffer GoldMembership = PassOffer.Membership("Gold", PassPriceType.MonthlyRate);

    private readonly SqliteRepositoryTestFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static DateTimeOffset Day(int n) => Day1.AddDays(n - 1);

    private SqliteCatalogProductRepository Catalog => new(_fixture.ConnectionFactory);

    private SqliteSeasonPriceHistoryRepository History => new(_fixture.ConnectionFactory);

    private ProductReconciliationService Reconciliation() => new(
        new SqliteCatalogProductRepository(_fixture.ConnectionFactory),
        new SqliteProductHistoryRepository(_fixture.ConnectionFactory),
        new SqliteUnitOfWorkFactory(_fixture.ConnectionFactory),
        logger: null,
        new SeasonPriceHistoryRecorder(new SqliteSeasonPriceHistoryRepository(_fixture.ConnectionFactory)));

    private static string Key(PassOffer offer) => offer.ToKey().ToString();

    private async Task<SourceOperationResult> CheckAsync(
        string fixture, DateTimeOffset at, HttpStatusCode status = HttpStatusCode.OK, string? goldCheckout = null)
    {
        var source = new SeasonPassCatalogSource(
            new SeasonPassFakeHttpClient(
                new RetrievalHttpResponse(status, "text/html", FixtureFile.ReadText("memberships-and-season-passes/" + fixture)),
                keyword => goldCheckout is not null && keyword == "WinterGoldSP2027"
                    ? SeasonPassFakeHttpClient.Checkout(goldCheckout)
                    : SeasonPassFakeHttpClient.OfficialCheckout(keyword)),
            new FakeClock(at));
        return await new CatalogSourceRegistration(source, Reconciliation()).ExecuteAsync(requestedDate: null, CancellationToken.None);
    }

    private async Task<CatalogProductRecord> RecordAsync(PassOffer offer) => (await Catalog.GetAsync(offer.ToKey()))!;

    /// <summary>What a successful check of the December page recorded before the fix: only the Membership offers.</summary>
    private async Task ReconcileMembershipsOnlyAsync(DateTimeOffset at)
    {
        var evidence = new SourceEvidence(
            SourceName, SeasonPassCatalogSource.PageUrl, at, RetrievalStatus.Verified, "Verified 0 Season Passes, 0 renewal offers, 2 Memberships (1 not available).", RetrievalStrategy.Html);
        await Reconciliation().ReconcileAsync(SourceCategory.SeasonPasses, evidence,
        [
            new ObservedProduct(GoldMembership.ToKey(), GoldMembership.DisplayName, 8m, "$8/mo", null, "Auto-renews After 12mo", false, null),
        ]);
    }

    [Fact]
    public async Task Phase25Install_ContinuesUnderTheSameIdentities_AppendingOnlyTheChangedPrices()
    {
        await CheckAsync("published-page.html", Day(1));

        var outcome = await CheckAsync("named-pass-page.html", Day(2));

        Assert.Equal(SourceOperationOutcomeKind.Success, outcome.Outcome);
        foreach (var pass in new[] { SilverPass, GoldPass, PrestigePass })
        {
            var record = await RecordAsync(pass);
            Assert.Equal(ProductLifecycleState.Active, record.LifecycleState);
            Assert.Equal(Day(2), record.LastVerifiedAt);
        }

        Assert.Equal([79m, 95m], (await History.GetHistoryAsync(Key(SilverPass))).Select(i => i.Amount));
        Assert.Equal([99m, 95m], (await History.GetHistoryAsync(Key(GoldPass))).Select(i => i.Amount));
        // Same $249, but the page no longer shows the crossed-out reference price: the established price-type
        // rule records that as a new interval (sale → standard) after the original one, which is kept as it was.
        var prestige = await History.GetHistoryAsync(Key(PrestigePass));
        Assert.Equal([249m, 249m], prestige.Select(i => i.Amount));
        Assert.Equal([PriceKind.Sale, PriceKind.StandardCatalog], prestige.Select(i => i.PriceKind));
        Assert.Equal(Day(1), prestige[0].FirstObservedAt);
        Assert.Equal(Day(2), prestige[1].FirstObservedAt);
        Assert.Equal([239m], (await History.GetHistoryAsync(Key(PrestigeRenewal))).Select(i => i.Amount));
        Assert.Equal([89m, 95m], (await History.GetHistoryAsync(Key(GoldRenewal))).Select(i => i.Amount)); // from the official checkout
        Assert.Equal([7m, 8m], (await History.GetHistoryAsync(Key(GoldMembership))).Select(i => i.Amount));
        Assert.DoesNotContain(await History.GetHistoryAsync(Key(GoldPass)), i => i.Amount is 8m or 20m);
    }

    [Fact]
    public async Task APassRetiredByTheMisreadPage_IsReactivatedWithItsHistoryIntact()
    {
        await CheckAsync("published-page.html", Day(1));
        await ReconcileMembershipsOnlyAsync(Day(2));
        await ReconcileMembershipsOnlyAsync(Day(3));
        Assert.Equal(ProductLifecycleState.Archived, (await RecordAsync(PrestigePass)).LifecycleState); // the reported symptom

        await CheckAsync("named-pass-page.html", Day(4));

        var prestige = await RecordAsync(PrestigePass);
        Assert.Equal(ProductLifecycleState.Active, prestige.LifecycleState);
        Assert.Equal(249m, prestige.CurrentPriceAmount);
        Assert.Equal(Day(4), prestige.LastVerifiedAt);
        Assert.Equal(1, (await Catalog.GetByCategoryAsync(SourceCategory.SeasonPasses, lifecycleState: null)).Count(r => r.DisplayName == PrestigePass.DisplayName));
        Assert.Equal([249m], (await History.GetHistoryAsync(Key(PrestigePass))).Select(i => i.Amount).Distinct());
    }

    [Fact]
    public async Task ALegacyKeyedPrestigeRetiredByTheMisreadPage_ComesBackUnderItsLegacyIdentity()
    {
        var legacyEvidence = new SourceEvidence(
            SourceName, new Uri("https://www.sixflags.com/carowinds/season-passes"), Day(1), RetrievalStatus.Verified, "1 season pass confirmed.", RetrievalStrategy.Html);
        await Reconciliation().ReconcileAsync(SourceCategory.SeasonPasses, legacyEvidence,
            [new ObservedProduct(CatalogProductKey.Parse(LegacyPrestigeKey), "2027 Prestige Pass", 229m, "$229", 275m, "Sale Price", false, null)]);
        await ReconcileMembershipsOnlyAsync(Day(2));
        await ReconcileMembershipsOnlyAsync(Day(3));
        Assert.Equal(ProductLifecycleState.Archived, (await Catalog.GetAsync(CatalogProductKey.Parse(LegacyPrestigeKey)))!.LifecycleState);

        await CheckAsync("named-pass-page.html", Day(4));

        var legacy = (await Catalog.GetAsync(CatalogProductKey.Parse(LegacyPrestigeKey)))!;
        Assert.Equal(ProductLifecycleState.Active, legacy.LifecycleState);
        Assert.Equal(249m, legacy.CurrentPriceAmount);
        Assert.Null(await Catalog.GetAsync(PrestigePass.ToKey())); // no duplicate Prestige row
        Assert.Equal([229m, 249m], (await History.GetHistoryAsync(LegacyPrestigeKey)).Select(i => i.Amount));
    }

    [Fact]
    public async Task APriceChange_AppendsOneNewInterval_KeepingTheEarlierOne()
    {
        await CheckAsync("named-pass-page.html", Day(1));

        await CheckAsync("named-pass-price-change-page.html", Day(2));

        var history = await History.GetHistoryAsync(Key(PrestigePass));
        Assert.Equal([249m, 259m], history.Select(i => i.Amount));
        Assert.Equal(Day(1), history[0].FirstObservedAt);
        Assert.Equal(259m, (await RecordAsync(PrestigePass)).CurrentPriceAmount);
    }

    [Fact]
    public async Task AnUnrecognizedOrMonthlyPassOption_KeepsThePrestigePassLastKnownGood_AcrossRepeatedChecks()
    {
        await CheckAsync("named-pass-page.html", Day(1));

        await CheckAsync("named-pass-unrecognized-option-page.html", Day(2));
        await CheckAsync("named-pass-unrecognized-option-page.html", Day(3));
        await CheckAsync("named-pass-shown-monthly-page.html", Day(4));

        var prestige = await RecordAsync(PrestigePass);
        Assert.Equal(ProductLifecycleState.Active, prestige.LifecycleState);
        Assert.Equal(0, prestige.ConsecutiveConfirmedAbsenceCount);
        Assert.Equal(249m, prestige.CurrentPriceAmount);
        Assert.Equal(Day(1), prestige.LastVerifiedAt); // shown with its own last verified time (stale), never re-stamped
        Assert.Equal(ProductLifecycleState.Active, (await RecordAsync(PrestigeRenewal)).LifecycleState);
        Assert.Equal(Day(4), (await RecordAsync(GoldPass)).LastVerifiedAt);
    }

    [Fact]
    public async Task AnUnavailableSource_ChangesNothing()
    {
        await CheckAsync("named-pass-page.html", Day(1));
        var before = await Catalog.GetByCategoryAsync(SourceCategory.SeasonPasses, lifecycleState: null);

        var unavailable = await CheckAsync("named-pass-page.html", Day(2), HttpStatusCode.ServiceUnavailable);
        var unreadable = await CheckAsync("truncated-data-page.html", Day(3));

        Assert.Equal(SourceOperationOutcomeKind.Failure, unavailable.Outcome);
        Assert.Equal(SourceOperationOutcomeKind.Failure, unreadable.Outcome);
        var after = await Catalog.GetByCategoryAsync(SourceCategory.SeasonPasses, lifecycleState: null);
        Assert.Equal(before.OrderBy(r => r.ProductKey), after.OrderBy(r => r.ProductKey));
    }

    [Fact]
    public async Task ATierGenuinelyGone_IsPendingAfterOneCheck_AndRetiredOnlyAfterTheSecond()
    {
        await CheckAsync("named-pass-page.html", Day(1));

        await CheckAsync("named-pass-missing-prestige-page.html", Day(2));
        Assert.Equal(ProductLifecycleState.PendingConfirmation, (await RecordAsync(PrestigePass)).LifecycleState);
        Assert.Equal(249m, (await RecordAsync(PrestigePass)).CurrentPriceAmount);

        await CheckAsync("named-pass-missing-prestige-page.html", Day(3));
        Assert.Equal(ProductLifecycleState.Archived, (await RecordAsync(PrestigePass)).LifecycleState);
        Assert.Equal([249m], (await History.GetHistoryAsync(Key(PrestigePass))).Select(i => i.Amount));
        Assert.Equal(ProductLifecycleState.Active, (await RecordAsync(GoldPass)).LifecycleState);
    }

    [Fact]
    public async Task TheGoldRenewal_ContinuesFromTheOfficialCheckout_UnderItsExistingIdentity()
    {
        await CheckAsync("published-page.html", Day(1)); // the page itself said "Renewals Just $89"

        await CheckAsync("named-pass-page.html", Day(2)); // the page no longer does; the checkout sells it at $95
        await CheckAsync("named-pass-page.html", Day(3), goldCheckout: "gold-renewal-changed.json");

        var renewal = await RecordAsync(GoldRenewal);
        Assert.Equal(ProductLifecycleState.Active, renewal.LifecycleState);
        Assert.Equal(99m, renewal.CurrentPriceAmount);
        Assert.Equal(Day(3), renewal.LastVerifiedAt);
        Assert.Equal([89m, 95m, 99m], (await History.GetHistoryAsync(Key(GoldRenewal))).Select(i => i.Amount));
        Assert.Equal(95m, (await RecordAsync(GoldPass)).CurrentPriceAmount); // never the renewal amount
    }

    [Fact]
    public async Task AnUnavailableCheckout_KeepsTheGoldRenewalLastKnownGood_AcrossRepeatedChecks()
    {
        await CheckAsync("named-pass-page.html", Day(1));

        await CheckAsync("named-pass-page.html", Day(2), goldCheckout: "no-packages.json");
        await CheckAsync("named-pass-page.html", Day(3), goldCheckout: "truncated.json");

        var renewal = await RecordAsync(GoldRenewal);
        Assert.Equal(ProductLifecycleState.Active, renewal.LifecycleState);
        Assert.Equal(0, renewal.ConsecutiveConfirmedAbsenceCount);
        Assert.Equal(95m, renewal.CurrentPriceAmount);
        Assert.Equal(Day(1), renewal.LastVerifiedAt);
        Assert.Equal(Day(3), (await RecordAsync(GoldPass)).LastVerifiedAt);
    }

    [Fact]
    public async Task ARenewalNoLongerSoldAnywhere_FollowsTheNormalAbsenceRule_WithoutTouchingItsPass()
    {
        await CheckAsync("named-pass-page.html", Day(1));

        await CheckAsync("named-pass-page.html", Day(2), goldCheckout: "gold-no-renewal.json");
        Assert.Equal(ProductLifecycleState.PendingConfirmation, (await RecordAsync(GoldRenewal)).LifecycleState);
        await CheckAsync("named-pass-page.html", Day(3), goldCheckout: "gold-no-renewal.json");

        Assert.Equal(ProductLifecycleState.Archived, (await RecordAsync(GoldRenewal)).LifecycleState);
        Assert.Equal([95m], (await History.GetHistoryAsync(Key(GoldRenewal))).Select(i => i.Amount));
        Assert.Equal(ProductLifecycleState.Active, (await RecordAsync(GoldPass)).LifecycleState);
        Assert.Equal(95m, (await RecordAsync(GoldPass)).CurrentPriceAmount);
    }
}
