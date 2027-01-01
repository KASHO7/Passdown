using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.PdfOutput;
using Carowinds.Passdown.Application.Preferences;
using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Application.Shows;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Catalog;
using Carowinds.Passdown.Domain.Shows;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using UglyToad.PdfPig;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 41B (docs/phase41b-season-pass-named-options.md): the full Passdown preview, through the real QuestPDF
/// generator, with the Season Pass rows the December 2026 official page verifies (Silver and Gold at the same
/// promotional price, Prestige with a folded renewal), a Membership row, a Daily Admission ticket, a Fast Lane
/// product and a show. In every template a verified Prestige Pass prints when Season Passes are included and its
/// row is on; renewal and Membership amounts never print in the Season Pass section; Daily Admission, Fast Lane,
/// Shows and Print Shows are unchanged. Synthetic data only.
/// </summary>
public sealed class Phase41BPrestigePassdownPdfTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);

    private const string ShowName = "Synthetic Holiday Revue";
    private const string AdmissionName = "Synthetic Single Day Ticket";
    private const string FastLaneName = "Synthetic Fast Lane";

    private static readonly PassOffer SilverPass = PassOffer.SeasonPass("Silver", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer GoldPass = PassOffer.SeasonPass("Gold", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer PrestigePass = PassOffer.SeasonPass("Prestige", PassPriceType.NewPurchase, 2027);
    private static readonly PassOffer GoldMembership = PassOffer.Membership("Gold", PassPriceType.MonthlyRate);

    private static AssociateProduct Catalog(PassOffer offer, decimal price, string display, decimal? comparison = null, bool include = true) =>
        new(
            AssociateProductIdentity.ForCatalogProduct(offer.ToKey().ToString()),
            offer.DisplayName,
            SourceCategory.SeasonPasses,
            IsCustom: false,
            OfficialPriceAmount: price,
            OfficialDisplayPrice: display,
            ComparisonPriceAmount: comparison,
            PriceQualifier: null,
            DateSpecific: false,
            ApplicableDate: null,
            AssociateVerificationInfo.NotCheckedYet,
            IncludeOnPdf: include,
            DisplayPriceOverride: null,
            PriceKind.StandardCatalog)
        { PassOffer = offer };

    private static AssociateProduct Dated(SourceCategory category, string packageId, string name, decimal price, DateOnly date) =>
        new(
            AssociateProductIdentity.ForDatedProduct(category, packageId),
            name,
            category,
            IsCustom: false,
            OfficialPriceAmount: price,
            OfficialDisplayPrice: $"${price:0}",
            ComparisonPriceAmount: null,
            PriceQualifier: null,
            DateSpecific: true,
            ApplicableDate: date,
            AssociateVerificationInfo.NotCheckedYet,
            IncludeOnPdf: true,
            DisplayPriceOverride: null,
            PriceKind.ExactDated);

    private static IReadOnlyList<AssociateProduct> Products(DateOnly date, bool includePrestige) =>
    [
        Catalog(SilverPass, 95m, "$95", 109m),
        Catalog(GoldPass, 95m, "$95", 109m),
        Catalog(PrestigePass, 249m, "$249", include: includePrestige) with { RenewalPriceAmount = 239m },
        Catalog(GoldMembership, 8m, "$8/mo") with { InitiationFeeAmount = 20m },
        Dated(SourceCategory.DatedAdmissionTickets, "SYN-ADM-1", AdmissionName, 64m, date),
        Dated(SourceCategory.DatedFastLane, "SYN-FL-1", FastLaneName, 57m, date),
    ];

    private sealed class Rig(bool includePrestige)
    {
        public FakeAssociatePassdownService Service { get; } = new();

        public ManualDebounceScheduler PreviewDebounce { get; } = new();

        public FakeAssociatePassdownTemplatePreferenceStore Templates { get; } = new();

        public AssociateViewModel Create()
        {
            Service.WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with
            {
                Products = Products(date, includePrestige),
                ShowSchedule = new(date, ShowScheduleState.Scheduled, [new ScheduledShow("SHOW-S-1", ShowName, "Plaza", [new TimeOnly(19, 0)])], false, FixedNow.AddHours(-1), FixedNow.AddHours(-1)),
            };

            var viewModel = new AssociateViewModel(
                Service,
                new FakeClock(FixedNow),
                autosaveDelay: new ManualDebounceScheduler().Delay,
                pdfExportService: new AssociatePassdownPdfExportService(new AssociatePassdownPdfGenerator()),
                pdfSavePicker: new FakePdfSaveFilePicker(),
                templatePreferenceStore: Templates,
                pdfRasterizer: new FakePdfRasterizer(),
                pdfPrintService: new FakePdfPrintService(),
                pdfPreviewLayoutStore: new InMemoryPdfPreviewLayoutPreferenceStore(),
                pdfPageImageFactory: new FakePdfPageImageFactory(),
                previewWorkScheduler: new InlinePreviewWorkScheduler(),
                previewDelay: PreviewDebounce.Delay);
            viewModel.Preview.UpdateAvailableWidth(1500);
            viewModel.Preview.UpdateViewport(460, 700, 1.0);
            return viewModel;
        }

        public async Task SettleAsync(AssociateViewModel viewModel)
        {
            for (var i = 0; i < 10 && !viewModel.Preview.PendingRefresh.IsCompleted; i++)
            {
                PreviewDebounce.ElapseLatest();
            }

            await viewModel.Preview.PendingRefresh.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private static async Task<string> PreviewTextAsync(AssociatePassdownTemplate template, bool seasonPasses, bool includePrestige = true)
    {
        var rig = new Rig(includePrestige);
        rig.Templates.Current = new AssociatePassdownTemplatePreference(template);
        var viewModel = rig.Create();
        await viewModel.PendingLoad;
        await viewModel.PendingTemplatePreferenceLoad;
        await rig.SettleAsync(viewModel);

        viewModel.IncludeSeasonPasses = seasonPasses;
        viewModel.IncludeShows = true;
        foreach (var row in viewModel.ShowRows)
        {
            row.IsSelected = true;
        }

        await rig.SettleAsync(viewModel);
        Assert.Equal(template, viewModel.Preview.CurrentDocument!.Template);
        return Text(viewModel.Preview.CurrentDocument.Bytes);
    }

    private static string Text(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return string.Join(" ", document.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
    }

    [Theory]
    [InlineData(AssociatePassdownTemplate.Classic)]
    [InlineData(AssociatePassdownTemplate.Modern)]
    [InlineData(AssociatePassdownTemplate.Compact)]
    public async Task SeasonPassesIncluded_PrintsSilverGoldAndPrestige_ButNoRenewalOrMembershipAmount(AssociatePassdownTemplate template)
    {
        var text = await PreviewTextAsync(template, seasonPasses: true);

        Assert.Contains(PrestigePass.DisplayName, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("$249", text, StringComparison.Ordinal);
        Assert.Contains(GoldPass.DisplayName, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(SilverPass.DisplayName, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("$95", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$239", text, StringComparison.Ordinal); // renewal: Products/Price History only
        Assert.DoesNotContain(GoldMembership.DisplayName, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("$8", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Renewal", text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(AssociatePassdownTemplate.Classic)]
    [InlineData(AssociatePassdownTemplate.Modern)]
    [InlineData(AssociatePassdownTemplate.Compact)]
    public async Task OtherSections_StillPrint_WithOrWithoutSeasonPasses(AssociatePassdownTemplate template)
    {
        foreach (var seasonPasses in new[] { true, false })
        {
            var text = await PreviewTextAsync(template, seasonPasses);

            Assert.Contains(AdmissionName, text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("$64", text, StringComparison.Ordinal);
            Assert.Contains(FastLaneName, text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("$57", text, StringComparison.Ordinal);
            Assert.Contains(ShowName, text, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(seasonPasses, text.Contains(PrestigePass.DisplayName, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task APrestigeRowSwitchedOff_IsLeftOut_WhileTheOtherPassesPrint()
    {
        var text = await PreviewTextAsync(AssociatePassdownTemplate.Classic, seasonPasses: true, includePrestige: false);

        Assert.DoesNotContain(PrestigePass.DisplayName, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("$249", text, StringComparison.Ordinal);
        Assert.Contains(GoldPass.DisplayName, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PrintShows_PrintsTheShow_AndNeverASeasonPassOrMembership()
    {
        var rig = new Rig(includePrestige: true);
        var viewModel = rig.Create();
        await viewModel.PendingLoad;
        viewModel.IncludeSeasonPasses = true;
        await rig.SettleAsync(viewModel);

        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        await viewModel.GuestShows.PendingGeneration;
        var guest = Text(viewModel.GuestShows.CurrentDocument!.Bytes);

        Assert.All(ShowName.Split(' '), word => Assert.Contains(word, guest, StringComparison.OrdinalIgnoreCase)); // a long name wraps beside its times
        Assert.DoesNotContain("Prestige", guest, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Membership", guest, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("$249", guest, StringComparison.Ordinal);
        viewModel.GuestShows.CloseCommand.Execute(null);
    }
}
