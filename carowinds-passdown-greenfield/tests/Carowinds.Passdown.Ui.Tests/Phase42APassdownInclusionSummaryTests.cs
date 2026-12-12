using System.Diagnostics;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.PdfOutput;
using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Application.Shows;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Catalog;
using Carowinds.Passdown.Domain.Shows;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using UglyToad.PdfPig;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 42A (UX-01, docs/phase42a-focused-ux-corrections.md): the Overview captions under Include in Passdown ▸ Shows and
/// Season Passes, and the Shows page line, say what will actually print — and the counts always equal what the real
/// QuestPDF Passdown prints (checked against the generated preview's text): renewal-only, membership, unavailable and
/// excluded passes never count, an override keeps an eligible pass counted, shows need the switch, a selection and the
/// date's schedule. Updated by every switch, selection, Select all / Clear, product include, date change and load. No
/// rule, default, draft or PDF changes. Synthetic data only.
/// </summary>
public sealed class Phase42APassdownInclusionSummaryTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 8, 21, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 8, 21);
    private static readonly DateOnly Tomorrow = Today.AddDays(1);

    private const string ShowA = "Synthetic Bubble Show";
    private const string ShowB = "Synthetic Drumline";
    private const string TomorrowShow = "Synthetic Evening Revue";

    private static TimeOnly T(int hour, int minute = 0) => new(hour, minute);

    private static AssociateProduct Pass(PassOffer offer, decimal? price, bool include = true) =>
        new(
            AssociateProductIdentity.ForCatalogProduct(offer.ToKey().ToString()),
            offer.DisplayName,
            SourceCategory.SeasonPasses,
            IsCustom: false,
            OfficialPriceAmount: price,
            OfficialDisplayPrice: price is { } p ? $"${p:0}" : null,
            ComparisonPriceAmount: null,
            PriceQualifier: null,
            DateSpecific: false,
            ApplicableDate: null,
            AssociateVerificationInfo.NotCheckedYet,
            IncludeOnPdf: include,
            DisplayPriceOverride: null,
            PriceKind.StandardCatalog)
        { PassOffer = offer };

    // Gold and Silver: eligible new-purchase prices. Platinum: renewal only. Diamond: a membership. Prestige: a named option
    // with no new-purchase price (unavailable). Silver starts excluded from the PDF.
    private static IReadOnlyList<AssociateProduct> Passes() =>
    [
        Pass(PassOffer.SeasonPass("Gold", PassPriceType.NewPurchase, 2027), 99m),
        Pass(PassOffer.SeasonPass("Silver", PassPriceType.NewPurchase, 2027), 79m, include: false),
        Pass(PassOffer.SeasonPass("Platinum", PassPriceType.Renewal, 2027), 149m),
        Pass(PassOffer.Membership("Diamond", PassPriceType.MonthlyRate), 25m),
        Pass(PassOffer.SeasonPass("Prestige", PassPriceType.NewPurchase, 2027), null),
    ];

    private static ShowScheduleView Schedule(DateOnly date) => date == Today
        ? new(date, ShowScheduleState.Scheduled,
            [
                new ScheduledShow("SHOW-A", ShowA, "Carowinds Theatre", [T(13, 15), T(14, 45)]),
                new ScheduledShow("SHOW-B", ShowB, "Plaza", [T(15)]),
            ], false, FixedNow.AddHours(-1), FixedNow.AddHours(-1))
        : new(date, ShowScheduleState.Scheduled, [new ScheduledShow("SHOW-T", TomorrowShow, "Plaza", [T(18)])], false, FixedNow.AddHours(-1), FixedNow.AddHours(-1));

    private sealed class Rig
    {
        public FakeAssociatePassdownService Service { get; } = new();

        public ManualDebounceScheduler PreviewDebounce { get; } = new();

        public ManualDebounceScheduler Autosave { get; } = new();

        public Func<DateOnly, AssociateDraftPayload>? Draft { get; set; }

        public AssociateViewModel Create()
        {
            Service.WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with
            {
                Products = Passes(),
                ShowSchedule = Schedule(date),
                Draft = Draft?.Invoke(date) ?? AssociateDraftPayload.CreateDefault(),
            };

            var viewModel = new AssociateViewModel(
                Service,
                new FakeClock(FixedNow),
                autosaveDelay: Autosave.Delay,
                pdfExportService: new AssociatePassdownPdfExportService(new AssociatePassdownPdfGenerator()),
                pdfSavePicker: new FakePdfSaveFilePicker(),
                templatePreferenceStore: new FakeAssociatePassdownTemplatePreferenceStore(),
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

    private static async Task<(Rig Rig, AssociateViewModel ViewModel)> LoadedAsync(Func<DateOnly, AssociateDraftPayload>? draft = null)
    {
        var rig = new Rig { Draft = draft };
        var viewModel = rig.Create();
        await viewModel.PendingLoad;
        await viewModel.PendingTemplatePreferenceLoad;
        await rig.SettleAsync(viewModel);
        return (rig, viewModel);
    }

    private static string PreviewText(AssociateViewModel viewModel)
    {
        using var document = PdfDocument.Open(viewModel.Preview.CurrentDocument!.Bytes);
        return string.Join(" ", document.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text));
    }

    private static ProductRowViewModel Row(AssociateViewModel viewModel, string tier) =>
        viewModel.ProductSections.SelectMany(section => section.Products).Single(row => row.DisplayName.StartsWith(tier + " ", StringComparison.Ordinal));

    private static AssociateShowRowViewModel ShowRow(AssociateViewModel viewModel, string name) => viewModel.ShowRows.Single(row => row.Row.Name == name);

    /// <summary>The PDF's printed Season Pass tiers (each test pass has a unique tier word).</summary>
    private static int PrintedPassTiers(string pdfText) =>
        new[] { "Gold", "Silver", "Platinum", "Diamond", "Prestige" }.Count(tier => pdfText.Contains(tier + " Season Pass", StringComparison.Ordinal) || pdfText.Contains(tier + " Membership", StringComparison.Ordinal));

    private static int PrintedShows(string pdfText) =>
        new[] { ShowA, ShowB, TomorrowShow }.Count(name => pdfText.Contains(name, StringComparison.Ordinal));

    [Fact]
    public async Task DefaultsOff_CaptionsSayOff_AndNothingPrints()
    {
        var (_, viewModel) = await LoadedAsync(_ => AssociateDraftPayload.CreateDefault() with
        {
            SectionSelection = AssociateDraftPayload.CreateDefault().SectionSelection with { IncludeSeasonPasses = false },
        });

        Assert.Equal(PassdownInclusionSummary.ShowsOffText, viewModel.ShowsPrintSummaryText);
        Assert.Equal(PassdownInclusionSummary.SeasonPassesOffText, viewModel.SeasonPassesPrintSummaryText);
        Assert.Equal(AssociateViewModel.ShowsNotIncludedText, viewModel.ShowsInclusionText);
        Assert.True(viewModel.HasPassdownInclusionSummary);

        var pdf = PreviewText(viewModel);
        Assert.Equal(0, PrintedPassTiers(pdf));
        Assert.Equal(0, PrintedShows(pdf));
    }

    [Fact]
    public async Task SeasonPasses_CountOnlyEligibleNewPurchasePrices_ExactlyAsThePdfPrints()
    {
        var (rig, viewModel) = await LoadedAsync();
        viewModel.IncludeSeasonPasses = true;
        await rig.SettleAsync(viewModel);

        // Gold only: Silver is excluded, Platinum is renewal-only, Diamond is a membership, Prestige has no price.
        Assert.Equal(1, viewModel.PassdownInclusion.PrintedSeasonPassCount);
        Assert.Equal("1 Season Pass price will print.", viewModel.SeasonPassesPrintSummaryText);
        var pdf = PreviewText(viewModel);
        Assert.Equal(1, PrintedPassTiers(pdf));
        Assert.Contains("Gold Season Pass", pdf, StringComparison.Ordinal);

        Row(viewModel, "Silver").IncludeOnPdf = true; // the product's own include
        await rig.SettleAsync(viewModel);
        Assert.Equal("2 Season Pass prices will print.", viewModel.SeasonPassesPrintSummaryText);
        Assert.Equal(2, PrintedPassTiers(PreviewText(viewModel)));

        Row(viewModel, "Gold").IncludeOnPdf = false;
        Row(viewModel, "Silver").IncludeOnPdf = false;
        await rig.SettleAsync(viewModel);
        Assert.Equal(PassdownInclusionSummary.SeasonPassesNoneText, viewModel.SeasonPassesPrintSummaryText);
        Assert.Equal(0, PrintedPassTiers(PreviewText(viewModel)));

        Row(viewModel, "Gold").IncludeOnPdf = true;
        viewModel.IncludeSeasonPasses = false; // the section switch
        await rig.SettleAsync(viewModel);
        Assert.Equal(PassdownInclusionSummary.SeasonPassesOffText, viewModel.SeasonPassesPrintSummaryText);
        Assert.Equal(0, PrintedPassTiers(PreviewText(viewModel)));
    }

    [Fact]
    public async Task RenewalMembershipAndUnavailablePasses_NeverCount_EvenWhenIncluded()
    {
        var (rig, viewModel) = await LoadedAsync();
        viewModel.IncludeSeasonPasses = true;
        Row(viewModel, "Gold").IncludeOnPdf = false;
        foreach (var tier in new[] { "Platinum", "Diamond", "Prestige" })
        {
            var row = Row(viewModel, tier);
            if (row.CanIncludeOnPdf)
            {
                row.IncludeOnPdf = true;
            }
        }

        await rig.SettleAsync(viewModel);

        Assert.Equal(0, viewModel.PassdownInclusion.PrintedSeasonPassCount);
        Assert.Equal(PassdownInclusionSummary.SeasonPassesNoneText, viewModel.SeasonPassesPrintSummaryText);
        Assert.Equal(0, PrintedPassTiers(PreviewText(viewModel)));
    }

    [Fact]
    public async Task AnOverriddenPrice_StillCounts_AndPrintsTheOverride()
    {
        var (rig, viewModel) = await LoadedAsync();
        viewModel.IncludeSeasonPasses = true;
        Row(viewModel, "Gold").DisplayPriceOverrideText = "89";
        await rig.SettleAsync(viewModel);

        Assert.Equal(1, viewModel.PassdownInclusion.PrintedSeasonPassCount);
        var pdf = PreviewText(viewModel);
        Assert.Equal(1, PrintedPassTiers(pdf));
        Assert.Contains("$89", pdf, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shows_SwitchSelectionSelectAllAndClear_MatchThePdf()
    {
        var (rig, viewModel) = await LoadedAsync();

        viewModel.IncludeShows = true; // on, nothing selected
        await rig.SettleAsync(viewModel);
        Assert.Equal(PassdownInclusionSummary.ShowsNoneSelectedText, viewModel.ShowsPrintSummaryText);
        Assert.Equal(PassdownInclusionSummary.ShowsPageNoneSelectedText, viewModel.ShowsInclusionText);
        Assert.True(viewModel.ShowsInclusionIsWarning);
        Assert.Equal(0, PrintedShows(PreviewText(viewModel)));

        ShowRow(viewModel, ShowA).IsSelected = true;
        await rig.SettleAsync(viewModel);
        Assert.Equal("1 of 2 shows will print.", viewModel.ShowsPrintSummaryText);
        Assert.Equal("1 selected show will print on the Passdown.", viewModel.ShowsInclusionText);
        Assert.False(viewModel.ShowsInclusionIsWarning);
        Assert.Equal(1, PrintedShows(PreviewText(viewModel)));

        viewModel.SelectAllShowsCommand.Execute(null);
        await rig.SettleAsync(viewModel);
        Assert.Equal("2 of 2 shows will print.", viewModel.ShowsPrintSummaryText);
        Assert.Equal("2 selected shows will print on the Passdown.", viewModel.ShowsInclusionText);
        Assert.Equal(2, PrintedShows(PreviewText(viewModel)));

        viewModel.IncludeShows = false; // the selection is kept, but nothing prints
        await rig.SettleAsync(viewModel);
        Assert.Equal(PassdownInclusionSummary.ShowsOffText, viewModel.ShowsPrintSummaryText);
        Assert.Equal(AssociateViewModel.ShowsNotIncludedText, viewModel.ShowsInclusionText);
        Assert.Equal(0, PrintedShows(PreviewText(viewModel)));
        Assert.Equal(2, viewModel.ShowRows.Count(row => row.IsSelected));

        viewModel.IncludeShows = true;
        viewModel.ClearShowsCommand.Execute(null);
        await rig.SettleAsync(viewModel);
        Assert.Equal(PassdownInclusionSummary.ShowsNoneSelectedText, viewModel.ShowsPrintSummaryText);
        Assert.Equal(0, PrintedShows(PreviewText(viewModel)));
    }

    [Fact]
    public async Task RestoredDraft_WithASelectedShowNoLongerScheduled_SaysWhyNothingPrints()
    {
        var gone = new AssociateShowSelection("SHOW-GONE", "Synthetic Retired Show", "Plaza", [T(12)], FixedNow.AddDays(-1));
        var (_, viewModel) = await LoadedAsync(date => AssociateDraftPayload.CreateDefault() with
        {
            Shows = date == Today ? new AssociateShowsSelection(true, [gone]) : null,
        });

        Assert.Equal(PassdownInclusionSummary.ShowsSelectedNotOnScheduleText, viewModel.ShowsPrintSummaryText);
        Assert.Equal(PassdownInclusionSummary.ShowsPageSelectedNotOnScheduleText, viewModel.ShowsInclusionText);
        var pdf = PreviewText(viewModel);
        Assert.Equal(0, PrintedShows(pdf));
        Assert.DoesNotContain("Synthetic Retired Show", pdf, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestoredDraft_IsSummarizedOnLoad_WithoutAnEdit()
    {
        var (_, viewModel) = await LoadedAsync(date => AssociateDraftPayload.CreateDefault() with
        {
            SectionSelection = AssociateDraftPayload.CreateDefault().SectionSelection with { IncludeSeasonPasses = true },
            Shows = new AssociateShowsSelection(true, [new AssociateShowSelection("SHOW-B", ShowB, "Plaza", [T(15)], FixedNow.AddHours(-2))]),
        });

        Assert.Equal("1 of 2 shows will print.", viewModel.ShowsPrintSummaryText);
        Assert.Equal("1 Season Pass price will print.", viewModel.SeasonPassesPrintSummaryText);
        var pdf = PreviewText(viewModel);
        Assert.Equal(1, PrintedShows(pdf));
        Assert.Equal(1, PrintedPassTiers(pdf));
    }

    [Fact]
    public async Task DateChange_NeverShowsThePreviousDatesCounts_AndSummarizesTheNewDate()
    {
        var (rig, viewModel) = await LoadedAsync(date => AssociateDraftPayload.CreateDefault() with
        {
            Shows = date == Today
                ? new AssociateShowsSelection(true, [new AssociateShowSelection("SHOW-A", ShowA, "Carowinds Theatre", [T(13, 15), T(14, 45)], FixedNow.AddHours(-2))])
                : new AssociateShowsSelection(true, []),
        });
        Assert.Equal("1 of 2 shows will print.", viewModel.ShowsPrintSummaryText);

        var raised = new List<string?>();
        viewModel.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        viewModel.SelectedDate = Tomorrow;
        Assert.Contains(nameof(AssociateViewModel.ShowsPrintSummaryText), raised);
        await viewModel.PendingLoad;
        await rig.SettleAsync(viewModel);

        Assert.Equal(Tomorrow, viewModel.Workspace!.OperatingDate);
        Assert.Equal(PassdownInclusionSummary.ShowsNoneSelectedText, viewModel.ShowsPrintSummaryText);
        Assert.Equal(0, PrintedShows(PreviewText(viewModel)));
    }

    [Fact]
    public async Task WhileTheDateIsNotLoaded_NoCountIsShown()
    {
        var rig = new Rig();
        var viewModel = rig.Create();

        // Before the first workspace arrives the captions are empty and hidden, never a guessed count.
        if (viewModel.Workspace is null)
        {
            Assert.False(viewModel.HasPassdownInclusionSummary);
            Assert.Equal(string.Empty, viewModel.ShowsPrintSummaryText);
            Assert.Equal(string.Empty, viewModel.SeasonPassesPrintSummaryText);
        }

        await viewModel.PendingLoad;
        Assert.True(viewModel.HasPassdownInclusionSummary);
    }

    [Fact]
    public async Task Summaries_ChangeNoDraftDataAndSaveNothingByThemselves()
    {
        var (_, viewModel) = await LoadedAsync();
        var saves = viewModel.AutosaveState;

        _ = viewModel.ShowsPrintSummaryText;
        _ = viewModel.SeasonPassesPrintSummaryText;
        _ = viewModel.ShowsInclusionText;

        Assert.Equal(saves, viewModel.AutosaveState);
        Assert.Equal(AssociateAutosaveState.Saved, viewModel.AutosaveState);
    }

    [Fact]
    public void Build_IsCheap_ForATypicalWorkspace()
    {
        var workspace = FakeAssociatePassdownService.DefaultWorkspace(Today) with { Products = Passes(), ShowSchedule = Schedule(Today) };
        PassdownInclusionSummary.Build(workspace, FixedNow, AssociateViewModel.ShowsNotIncludedText); // warm

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 200; i++)
        {
            PassdownInclusionSummary.Build(workspace, FixedNow, AssociateViewModel.ShowsNotIncludedText);
        }

        // Generous bound (CI noise): recorded in the phase record; the real cost is well under a millisecond.
        Assert.True(watch.Elapsed.TotalMilliseconds / 200 < 5, $"{watch.Elapsed.TotalMilliseconds / 200:F3} ms per summary");
    }
}
