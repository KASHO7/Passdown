using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.PdfOutput;
using Carowinds.Passdown.Application.Preferences;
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
/// Phase 41A follow-up (owner report: "Season passes and shows are not showing up in the preview"): the full Passdown
/// preview and the Print Shows preview, through the real QuestPDF generators, with a synthetic Season Pass and a
/// synthetic official show schedule. Season Passes and Shows print on the full Passdown exactly when their Include in
/// Passdown switches are on (and, for Shows, a show is selected), in every template; Print Shows prints the date's
/// whole confirmed schedule and never a Season Pass. Synthetic data only.
/// </summary>
public sealed class Phase41AFullPassdownSectionsRegressionTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 8, 21, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 8, 21);
    private static readonly DateOnly Tomorrow = Today.AddDays(1);

    private const string TodayShow = "Gazillion Bubble Show";
    private const string TomorrowShow = "Synthetic Evening Revue";

    private static readonly PassOffer GoldPass = PassOffer.SeasonPass("Gold", PassPriceType.NewPurchase, 2027);

    private static TimeOnly T(int hour, int minute = 0) => new(hour, minute);

    private static AssociateProduct SeasonPass() =>
        new(
            AssociateProductIdentity.ForCatalogProduct(GoldPass.ToKey().ToString()),
            GoldPass.DisplayName,
            SourceCategory.SeasonPasses,
            IsCustom: false,
            OfficialPriceAmount: 99m,
            OfficialDisplayPrice: "$99",
            ComparisonPriceAmount: null,
            PriceQualifier: null,
            DateSpecific: false,
            ApplicableDate: null,
            AssociateVerificationInfo.NotCheckedYet,
            IncludeOnPdf: true,
            DisplayPriceOverride: null,
            PriceKind.StandardCatalog)
        { PassOffer = GoldPass };

    private static ShowScheduleView Schedule(DateOnly date) => date == Today
        ? new(date, ShowScheduleState.Scheduled, [new ScheduledShow("SHOW-T-1", TodayShow, "Carowinds Theatre", [T(13, 15), T(14, 45)])], false, FixedNow.AddHours(-1), FixedNow.AddHours(-1))
        : new(date, ShowScheduleState.Scheduled, [new ScheduledShow("SHOW-T-2", TomorrowShow, "Plaza", [T(18)])], false, FixedNow.AddHours(-1), FixedNow.AddHours(-1));

    private sealed class Rig
    {
        public FakeAssociatePassdownService Service { get; } = new();

        public ManualDebounceScheduler PreviewDebounce { get; } = new();

        public ManualDebounceScheduler Autosave { get; } = new();

        public FakePdfPrintService Printer { get; } = new();

        public FakePdfSaveFilePicker Picker { get; } = new();

        public FakeAssociatePassdownTemplatePreferenceStore Templates { get; } = new();

        public AssociateViewModel Create()
        {
            Service.WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with
            {
                Products = [SeasonPass()],
                ShowSchedule = Schedule(date),
            };

            var viewModel = new AssociateViewModel(
                Service,
                new FakeClock(FixedNow),
                autosaveDelay: Autosave.Delay,
                pdfExportService: new AssociatePassdownPdfExportService(new AssociatePassdownPdfGenerator()),
                pdfSavePicker: Picker,
                templatePreferenceStore: Templates,
                pdfRasterizer: new FakePdfRasterizer(),
                pdfPrintService: Printer,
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

    private static async Task<(Rig Rig, AssociateViewModel ViewModel)> LoadedAsync(AssociatePassdownTemplate template = AssociatePassdownTemplate.Classic)
    {
        var rig = new Rig();
        rig.Templates.Current = new AssociatePassdownTemplatePreference(template);
        var viewModel = rig.Create();
        await viewModel.PendingLoad;
        await viewModel.PendingTemplatePreferenceLoad;
        await rig.SettleAsync(viewModel);
        Assert.Equal(template, viewModel.SelectedTemplateOption.Value);
        return (rig, viewModel);
    }

    private static async Task IncludeAsync(Rig rig, AssociateViewModel viewModel, bool seasonPasses, bool shows)
    {
        viewModel.IncludeSeasonPasses = seasonPasses;
        viewModel.IncludeShows = shows;
        foreach (var row in viewModel.ShowRows)
        {
            row.IsSelected = true;
        }

        await rig.SettleAsync(viewModel);
    }

    private static string Text(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return string.Join(" ", document.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text)).Replace(' ', ' ');
    }

    private static string PreviewText(AssociateViewModel viewModel) => Text(viewModel.Preview.CurrentDocument!.Bytes);

    [Fact]
    public async Task NewDate_BuiltInDefaults_LeaveSeasonPassesAndShowsOff_SoNeitherPrints()
    {
        // The owner-visible symptom on a date with no saved draft: the built-in Include in Passdown defaults have
        // Season Passes and Shows off, and no show is ever pre-selected (spec §12, Phase 21C/31D) — unchanged since 40E1.
        var (_, viewModel) = await LoadedAsync();

        Assert.False(viewModel.IncludeSeasonPasses);
        Assert.False(viewModel.IncludeShows);
        Assert.All(viewModel.ShowRows, row => Assert.False(row.IsSelected));
        var text = PreviewText(viewModel);
        Assert.DoesNotContain(GoldPass.DisplayName, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TodayShow, text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(AssociatePassdownTemplate.Classic)]
    [InlineData(AssociatePassdownTemplate.Modern)]
    [InlineData(AssociatePassdownTemplate.Compact)]
    public async Task BothSectionsIncluded_PrintSeasonPassesAndTheSelectedShows_InEveryTemplate(AssociatePassdownTemplate template)
    {
        var (rig, viewModel) = await LoadedAsync(template);

        await IncludeAsync(rig, viewModel, seasonPasses: true, shows: true);

        var text = PreviewText(viewModel);
        Assert.Equal(template, viewModel.Preview.CurrentDocument!.Template);
        Assert.Contains(GoldPass.DisplayName, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("$99", text, StringComparison.Ordinal);
        Assert.Contains(TodayShow, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1:15", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AssociatePassdownTemplate.Classic, true, false)]
    [InlineData(AssociatePassdownTemplate.Classic, false, true)]
    [InlineData(AssociatePassdownTemplate.Modern, true, false)]
    [InlineData(AssociatePassdownTemplate.Modern, false, true)]
    [InlineData(AssociatePassdownTemplate.Compact, true, false)]
    [InlineData(AssociatePassdownTemplate.Compact, false, true)]
    public async Task EachSection_FollowsItsOwnSwitch(AssociatePassdownTemplate template, bool seasonPasses, bool shows)
    {
        var (rig, viewModel) = await LoadedAsync(template);

        await IncludeAsync(rig, viewModel, seasonPasses, shows);

        var text = PreviewText(viewModel);
        Assert.Equal(seasonPasses, text.Contains(GoldPass.DisplayName, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(shows, text.Contains(TodayShow, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ShowsSwitchOn_WithNoShowSelected_PrintsNoShows()
    {
        var (rig, viewModel) = await LoadedAsync();

        viewModel.IncludeShows = true;
        await rig.SettleAsync(viewModel);

        Assert.DoesNotContain(TodayShow, PreviewText(viewModel), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SwitchingDates_PrintsOnlyTheSelectedDatesShows()
    {
        var (rig, viewModel) = await LoadedAsync();
        await IncludeAsync(rig, viewModel, seasonPasses: true, shows: true);
        Assert.Contains(TodayShow, PreviewText(viewModel), StringComparison.OrdinalIgnoreCase);

        viewModel.SelectedDate = Tomorrow;
        await viewModel.PendingLoad;
        await IncludeAsync(rig, viewModel, seasonPasses: true, shows: true);

        var text = PreviewText(viewModel);
        Assert.Equal(Tomorrow, viewModel.Preview.CurrentDocument!.Date);
        Assert.Contains(TomorrowShow, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TodayShow, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(GoldPass.DisplayName, text, StringComparison.OrdinalIgnoreCase); // the current Season Pass price applies to every date
    }

    [Fact]
    public async Task PrintShows_PrintsTheWholeConfirmedSchedule_NeverSeasonPasses_AndLeavesThePassdownPreviewAlone()
    {
        var (rig, viewModel) = await LoadedAsync();
        await IncludeAsync(rig, viewModel, seasonPasses: true, shows: true);
        var passdownBytes = viewModel.Preview.CurrentDocument!.Bytes;
        var savesBefore = rig.Service.SaveCalls.Count;

        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        await viewModel.GuestShows.PendingGeneration;
        var guest = Text(viewModel.GuestShows.CurrentDocument!.Bytes);
        Assert.Contains(TodayShow, guest, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(GoldPass.DisplayName, guest, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("$99", guest, StringComparison.Ordinal);
        Assert.DoesNotContain("Season Pass", guest, StringComparison.OrdinalIgnoreCase);

        await viewModel.GuestShows.PrintCommand.ExecuteAsync(null);
        await viewModel.GuestShows.SavePdfCommand.ExecuteAsync(null);
        Assert.Same(viewModel.GuestShows.CurrentDocument.Bytes, rig.Printer.Requests.Single().PdfBytes);
        Assert.Same(viewModel.GuestShows.CurrentDocument.Bytes, rig.Picker.Calls.Single().Bytes);
        viewModel.GuestShows.CloseCommand.Execute(null);

        // The full Passdown preview, its sections and the draft are untouched by Print Shows.
        await rig.SettleAsync(viewModel);
        Assert.Same(passdownBytes, viewModel.Preview.CurrentDocument!.Bytes);
        Assert.True(viewModel.IncludeSeasonPasses);
        Assert.True(viewModel.IncludeShows);
        Assert.Equal(savesBefore, rig.Service.SaveCalls.Count);
    }

    [Theory]
    [InlineData(ShowScheduleState.ParkClosed)]
    [InlineData(ShowScheduleState.NotPublished)]
    [InlineData(ShowScheduleState.NotChecked)]
    [InlineData(ShowScheduleState.CouldNotCheck)]
    public async Task UnconfirmedSchedules_PrintNoShowsAnywhere_ButSeasonPassesStillPrint(ShowScheduleState state)
    {
        var rig = new Rig();
        var viewModel = rig.Create();
        rig.Service.WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with
        {
            Products = [SeasonPass()],
            ShowSchedule = new ShowScheduleView(date, state, [], false, null, null),
        };
        viewModel.SelectedDate = Tomorrow;
        await viewModel.PendingLoad;
        await IncludeAsync(rig, viewModel, seasonPasses: true, shows: true);

        Assert.Empty(viewModel.ShowRows);
        Assert.Contains(GoldPass.DisplayName, PreviewText(viewModel), StringComparison.OrdinalIgnoreCase);

        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        await viewModel.GuestShows.PendingGeneration;
        Assert.Null(viewModel.GuestShows.CurrentDocument);
        Assert.True(viewModel.GuestShows.HasUnavailableMessage);
        Assert.Empty(rig.Service.SaveCalls);
    }
}
