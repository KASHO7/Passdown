using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Catalog;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.Tests.TestSupport;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Catalog;
using Carowinds.Passdown.Domain.Retrieval;

namespace Carowinds.Passdown.Application.Tests.Associate;

/// <summary>
/// Phase 41B (docs/phase41b-season-pass-named-options.md): what the Associate workspace builds from the
/// Season Pass catalog the December 2026 official page verifies — Silver, Gold and Prestige passes at
/// their new-purchase prices (Prestige with its renewal folded on), Memberships as their own monthly
/// rows. A verified Prestige Pass is a selectable Passdown row in the Season Passes section; renewal and
/// Membership amounts never become Season Pass rows; manual overrides and Include choices stay attached
/// to the product across a price change and across a retire/reactivate cycle. Fixture values only.
/// </summary>
public class Phase41BPrestigeSelectionTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 11);
    private const string SourceName = "Carowinds Season Passes";

    private static readonly PassOffer SilverPass = PassOffer.SeasonPass("Silver", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer GoldPass = PassOffer.SeasonPass("Gold", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer PrestigePass = PassOffer.SeasonPass("Prestige", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer PrestigeRenewal = PassOffer.SeasonPass("Prestige", PassPriceType.Renewal, 2027);
    private static readonly PassOffer GoldMembership = PassOffer.Membership("Gold", PassPriceType.MonthlyRate);
    private static readonly PassOffer GoldInitiation = PassOffer.Membership("Gold", PassPriceType.InitiationFee);
    private static readonly PassOffer PrestigeMembership = PassOffer.Membership("Prestige", PassPriceType.MonthlyRate);

    private static string Identity(PassOffer offer) => AssociateProductIdentity.ForCatalogProduct(offer.ToKey().ToString());

    private static Task SeedAsync(
        InMemoryCatalogProductRepository catalog, PassOffer offer, decimal? price, string? display,
        decimal? comparison = null, string? qualifier = null, ProductLifecycleState state = ProductLifecycleState.Active)
    {
        var evidence = new SourceEvidence(
            SourceName, new Uri("https://www.sixflags.com/carowinds/memberships-and-season-passes"), FixedNow, RetrievalStatus.Verified,
            "Verified 3 Season Passes, 1 renewal offer, 2 Memberships (1 not available).", RetrievalStrategy.Html);
        return catalog.UpsertAsync(new CatalogProductUpsert(
            offer.ToKey(), offer.DisplayName, state, FixedNow, FixedNow, FixedNow,
            ConsecutiveConfirmedAbsenceCount: 0,
            ArchivedAt: state == ProductLifecycleState.Archived ? FixedNow : null,
            ArchivedReason: state == ProductLifecycleState.Archived ? "Missing from two successful checks." : null,
            CurrentPriceAmount: price, CurrentDisplayPrice: display, ComparisonPriceAmount: comparison, PriceQualifier: qualifier,
            DateSpecific: false, ApplicableDate: null, LastEvidence: evidence));
    }

    private static async Task<InMemoryCatalogProductRepository> DecemberCatalogAsync(decimal prestigePrice = 249m)
    {
        var catalog = new InMemoryCatalogProductRepository();
        await SeedAsync(catalog, SilverPass, 95m, "$95", 109m);
        await SeedAsync(catalog, GoldPass, 95m, "$95", 109m);
        await SeedAsync(catalog, PrestigePass, prestigePrice, $"${prestigePrice:0}");
        await SeedAsync(catalog, PrestigeRenewal, 239m, "$239");
        await SeedAsync(catalog, GoldMembership, 8m, "$8/mo", qualifier: "Auto-renews After 12mo");
        await SeedAsync(catalog, GoldInitiation, 20m, "$20", qualifier: "$20 initiation fee due today");
        await SeedAsync(catalog, PrestigeMembership, 20m, "$20/mo", qualifier: "Auto-renews After 12mo");
        return catalog;
    }

    private static AssociatePassdownService Service(InMemoryCatalogProductRepository catalog, InMemoryAssociateDraftRepository drafts)
    {
        var clock = new FakeClock(FixedNow);
        return new AssociatePassdownService(
            drafts, new InMemoryDatedResultRepository(), catalog, new FakeRefreshOrchestrator(),
            new OperationalNotesService(new InMemoryOperationalNoteRepository(), clock), clock);
    }

    private static AssociateProduct Row(AssociateWorkspace workspace, PassOffer offer) =>
        Assert.Single(workspace.Products, p => offer.Equals(p.PassOffer));

    [Fact]
    public async Task VerifiedPrestigePass_IsASelectableSeasonPassRow_WithItsRenewalFoldedNotPrinted()
    {
        var workspace = await Service(await DecemberCatalogAsync(), new InMemoryAssociateDraftRepository()).LoadAssociateDateAsync(Today);

        var prestige = Row(workspace, PrestigePass);
        Assert.Equal(249m, prestige.OfficialPriceAmount);
        Assert.Equal(239m, prestige.RenewalPriceAmount);
        Assert.Equal(PassPriceUnit.OneTime, prestige.PriceUnit);
        Assert.True(prestige.IsPassdownExportable);
        Assert.False(prestige.IsUnavailablePassOption);
        Assert.True(prestige.IncludeOnPdf);
        Assert.DoesNotContain(workspace.Products, p => PrestigeRenewal.Equals(p.PassOffer));
    }

    [Fact]
    public async Task SeasonPassesSection_HoldsExactlyTheThreeNewPurchasePasses_MembershipsStayInTheirOwnSection()
    {
        var workspace = await Service(await DecemberCatalogAsync(), new InMemoryAssociateDraftRepository()).LoadAssociateDateAsync(Today);

        var resolved = ProductDisplaySectionResolver.ResolveAll(workspace.Products.Where(p => !p.IsCustom)).ToList();
        Assert.Equal(
            new[] { GoldPass, PrestigePass, SilverPass }.Select(o => o.DisplayName).Order(),
            resolved.Where(e => e.Section == ProductDisplaySection.SeasonPasses).Select(e => e.Product.DisplayName).Order());
        Assert.All(
            resolved.Where(e => e.Section == ProductDisplaySection.Memberships).Select(e => e.Product),
            membership =>
            {
                Assert.False(membership.IsPassdownExportable);
                Assert.Equal(PassPriceUnit.PerMonth, membership.PriceUnit);
            });
        Assert.Equal(20m, Row(workspace, GoldMembership).InitiationFeeAmount);
    }

    [Fact]
    public async Task AManualOverrideAndExclusion_StayOnThePrestigePass_AcrossAnOfficialPriceChange()
    {
        var drafts = new InMemoryAssociateDraftRepository();
        var catalog = await DecemberCatalogAsync();
        var service = Service(catalog, drafts);
        await service.SaveDraftAsync(Today, AssociateDraftPayload.CreateDefault() with
        {
            ProductOverrides = new Dictionary<string, ProductDraftOverride>
            {
                [Identity(PrestigePass)] = new(IncludeOnPdf: true, DisplayPriceOverride: 229m),
                [Identity(SilverPass)] = new(IncludeOnPdf: false, DisplayPriceOverride: null),
            },
        });

        await SeedAsync(catalog, PrestigePass, 259m, "$259"); // the next verified check publishes a new price
        var workspace = await service.LoadAssociateDateAsync(Today);

        var prestige = Row(workspace, PrestigePass);
        Assert.Equal(259m, prestige.OfficialPriceAmount); // official cache updated
        Assert.Equal(229m, prestige.DisplayPriceOverride); // manual override untouched by retrieval
        Assert.Equal(229m, prestige.EffectiveDisplayPrice);
        Assert.False(Row(workspace, SilverPass).IncludeOnPdf);
        Assert.True(Row(workspace, GoldPass).IncludeOnPdf);
    }

    [Fact]
    public async Task ARetiredPrestigePass_LeavesTheWorkspace_AndReturnsWithItsOverrideWhenVerifiedAgain()
    {
        var drafts = new InMemoryAssociateDraftRepository();
        var catalog = await DecemberCatalogAsync();
        var service = Service(catalog, drafts);
        await service.SaveDraftAsync(Today, AssociateDraftPayload.CreateDefault() with
        {
            ProductOverrides = new Dictionary<string, ProductDraftOverride> { [Identity(PrestigePass)] = new(IncludeOnPdf: true, DisplayPriceOverride: 229m) },
        });

        await SeedAsync(catalog, PrestigePass, 249m, "$249", state: ProductLifecycleState.Archived);
        Assert.DoesNotContain((await service.LoadAssociateDateAsync(Today)).Products, p => PrestigePass.Equals(p.PassOffer)); // the reported symptom

        await SeedAsync(catalog, PrestigePass, 249m, "$249");
        var prestige = Row(await service.LoadAssociateDateAsync(Today), PrestigePass);
        Assert.Equal(229m, prestige.DisplayPriceOverride);
        Assert.True(prestige.IsPassdownExportable);
    }
}
