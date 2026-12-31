using System.Text.RegularExpressions;
using Carowinds.Passdown.Application.PdfOutput;
using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Application.Shows;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Documents.Shows;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 41A (docs/phase41a-guest-shows-printing.md): Passdown → Shows → Print Shows. The overlay prints or saves the
/// guest Shows schedule for the open date only — one generated document for preview, Print and Save PDF — never
/// writes the draft, explains dates with nothing to print, and closes when the date changes. Synthetic show data.
/// </summary>
public sealed class Phase41AGuestShowsPrintTests
{
    /// <summary>2026-08-21 11:00 AM Eastern.</summary>
    private static readonly DateTimeOffset FixedNow = new(2026, 8, 21, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 8, 21);
    private static readonly DateOnly Tomorrow = Today.AddDays(1);

    private static TimeOnly T(int hour, int minute = 0) => new(hour, minute);

    private static readonly ScheduledShow Parade = new("SHOW-030-00174", "Splash Parade", null, [T(12), T(17)]);
    private static readonly ScheduledShow Bubbles = new("SHOW-030-00178", "Gazillion Bubble Show", "Carowinds Theatre", [T(13, 15), T(14, 45)]);
    private static readonly ScheduledShow Trivia = new("SHOW-030-00182", "Uncle Sam's American Trivia", "Plaza", [T(10, 30)]);

    private static ShowScheduleView Scheduled(DateOnly date, params ScheduledShow[] shows) =>
        new(date, ShowScheduleState.Scheduled, shows, false, FixedNow.AddHours(-1), FixedNow.AddHours(-1));

    private sealed class TitledSavePicker : IPdfSaveFilePicker
    {
        public List<(byte[] Bytes, string FileName, string? Title)> Calls { get; } = [];

        public PdfSaveResult Result { get; set; } = PdfSaveResult.Saved("/synthetic/show-schedule.pdf");

        public Task<PdfSaveResult> SaveAsync(byte[] pdfBytes, string suggestedFileName, CancellationToken cancellationToken = default)
        {
            Calls.Add((pdfBytes, suggestedFileName, null));
            return Task.FromResult(Result);
        }

        public Task<PdfSaveResult> SaveAsync(byte[] pdfBytes, string suggestedFileName, string dialogTitle, CancellationToken cancellationToken = default)
        {
            Calls.Add((pdfBytes, suggestedFileName, dialogTitle));
            return Task.FromResult(Result);
        }
    }

    private sealed class Harness
    {
        public FakeAssociatePassdownService Service { get; } = new();

        public FakePdfRasterizer Rasterizer { get; } = new();

        public FakePdfPageImageFactory Images { get; } = new();

        public FakePdfPrintService Printer { get; } = new();

        public TitledSavePicker Picker { get; } = new();

        public InlinePreviewWorkScheduler Scheduler { get; } = new();

        public ManualDebounceScheduler Autosave { get; } = new();

        public AssociateViewModel Create(bool withRasterizer = true) => new(
            Service,
            new FakeClock(FixedNow),
            autosaveDelay: Autosave.Delay,
            pdfExportService: new ContentEchoPdfExportService(),
            pdfSavePicker: Picker,
            templatePreferenceStore: new FakeAssociatePassdownTemplatePreferenceStore(),
            pdfRasterizer: withRasterizer ? Rasterizer : null,
            pdfPrintService: Printer,
            pdfPageImageFactory: Images,
            previewWorkScheduler: Scheduler);
    }

    private static async Task<(Harness Harness, AssociateViewModel ViewModel)> OpenAsync(bool withRasterizer = true, Action<Harness>? arrange = null)
    {
        var harness = new Harness();
        harness.Service.ShowSchedules[Today] = Scheduled(Today, Bubbles, Parade, Trivia);
        harness.Service.ShowSchedules[Tomorrow] = Scheduled(Tomorrow, Parade);
        arrange?.Invoke(harness);
        var viewModel = harness.Create(withRasterizer);
        await viewModel.PendingLoad;
        return (harness, viewModel);
    }

    [Fact]
    public async Task PrintShows_PreparesTheOpenDatesGuestSchedule_WithAPreviewOfTheGeneratedPages()
    {
        var (harness, viewModel) = await OpenAsync();
        Assert.True(viewModel.OpenGuestShowsCommand.CanExecute(null));

        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        var shows = viewModel.GuestShows;
        await shows.PendingGeneration;

        Assert.True(shows.IsOpen);
        Assert.Equal("Friday, August 21, 2026", shows.DateText);
        Assert.Equal(Today, shows.CurrentDocument!.Date);
        Assert.Equal(1, shows.CurrentDocument.PageCount);
        Assert.Equal("1 page · US Letter", shows.PageSummary);
        Assert.False(shows.HasPagesNotice);
        Assert.False(shows.HasUnavailableMessage);
        Assert.False(shows.ShowsPreviewPlaceholder);

        // The preview is the generated PDF's own page, rendered from exactly the bytes Print and Save use.
        var page = Assert.Single(shows.PreviewPages);
        Assert.Single(harness.Rasterizer.Opened, bytes => ReferenceEquals(bytes, shows.CurrentDocument.Bytes));
        Assert.Equal("Show schedule preview, page 1 of 1", page.AccessibleName);
        Assert.Equal(GuestShowsPrintViewModel.PreviewPageWidth, page.DisplayWidth);
        Assert.True(shows.PrintCommand.CanExecute(null));
        Assert.True(shows.SavePdfCommand.CanExecute(null));
    }

    [Fact]
    public async Task PrintAndSave_HandOnTheSameDocument_ForTheSelectedDate()
    {
        var (harness, viewModel) = await OpenAsync();
        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        var shows = viewModel.GuestShows;
        await shows.PendingGeneration;
        var document = shows.CurrentDocument!;

        await shows.PrintCommand.ExecuteAsync(null);
        await shows.SavePdfCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Printer.Requests);
        Assert.Same(document.Bytes, request.PdfBytes);
        Assert.Equal("Carowinds Show Schedule 2026-08-21", request.DocumentName);
        Assert.Equal(1, request.PageCount);

        var save = Assert.Single(harness.Picker.Calls);
        Assert.Same(document.Bytes, save.Bytes);
        Assert.Equal("Carowinds-Show-Schedule-2026-08-21.pdf", save.FileName);
        Assert.Equal("Save Show Schedule PDF", save.Title);
        Assert.Equal("Show schedule PDF saved.", shows.StatusMessage);
        Assert.False(shows.StatusIsError);
    }

    [Fact]
    public async Task Print_ReportsThePrinter_AndKeepsCancelQuiet_AndExplainsFailure()
    {
        var (harness, viewModel) = await OpenAsync();
        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        var shows = viewModel.GuestShows;
        await shows.PendingGeneration;

        await shows.PrintCommand.ExecuteAsync(null);
        Assert.Equal("Sent to Microsoft Print to PDF.", shows.StatusMessage);

        harness.Printer.Result = _ => PdfPrintResult.Cancelled();
        await shows.PrintCommand.ExecuteAsync(null);
        Assert.Null(shows.StatusMessage);

        harness.Printer.Result = _ => PdfPrintResult.Failed("The printer is offline.");
        await shows.PrintCommand.ExecuteAsync(null);
        Assert.Equal("The printer is offline.", shows.StatusMessage);
        Assert.True(shows.StatusIsError);
    }

    [Fact]
    public async Task OpeningPrintingAndSaving_NeverWriteTheDraft()
    {
        var (harness, viewModel) = await OpenAsync();
        var draftBefore = viewModel.Workspace!.Draft;
        var savesBefore = harness.Service.SaveCalls.Count;

        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        await viewModel.GuestShows.PendingGeneration;
        await viewModel.GuestShows.PrintCommand.ExecuteAsync(null);
        await viewModel.GuestShows.SavePdfCommand.ExecuteAsync(null);
        viewModel.GuestShows.CloseCommand.Execute(null);
        harness.Autosave.ElapseLatest();
        await viewModel.PendingAutosave;

        Assert.Equal(savesBefore, harness.Service.SaveCalls.Count);
        Assert.Same(draftBefore, viewModel.Workspace!.Draft);
        Assert.Empty(harness.Service.CheckOnlineCalls); // never retrieves online
        Assert.Null(harness.Service.StoredDraft(Today));
    }

    [Fact]
    public async Task TheGuestSchedule_IsTheWholeOfficialSchedule_NotThePassdownSelection()
    {
        var (_, viewModel) = await OpenAsync();
        viewModel.IncludeShows = true;
        viewModel.ShowRows.Single(row => row.Name == "Splash Parade").IsSelected = true;

        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        await viewModel.GuestShows.PendingGeneration;

        Assert.NotNull(viewModel.GuestShows.CurrentDocument);
        Assert.Equal(["Uncle Sam's American Trivia", "Splash Parade", "Gazillion Bubble Show"], viewModel.GuestShows.CurrentModel!.Shows.Select(row => row.Name));
    }

    [Fact]
    public async Task ChangingTheDate_ClosesPrintShows_AndReopeningUsesTheNewDate()
    {
        var (_, viewModel) = await OpenAsync();
        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        await viewModel.GuestShows.PendingGeneration;
        Assert.True(viewModel.GuestShows.IsOpen);

        viewModel.SelectedDate = Tomorrow;
        Assert.False(viewModel.GuestShows.IsOpen);
        Assert.Null(viewModel.GuestShows.CurrentDocument);
        Assert.Empty(viewModel.GuestShows.PreviewPages);
        await viewModel.PendingLoad;

        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        await viewModel.GuestShows.PendingGeneration;

        Assert.Equal("Saturday, August 22, 2026", viewModel.GuestShows.DateText);
        Assert.Equal(Tomorrow, viewModel.GuestShows.CurrentDocument!.Date);
    }

    [Fact]
    public async Task AGenerationStillRunning_WhenTheDateChanges_IsDiscarded()
    {
        var (harness, viewModel) = await OpenAsync();
        var gate = harness.Scheduler.HoldNext();
        var opening = viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        Assert.True(viewModel.GuestShows.IsGenerating);
        Assert.False(viewModel.GuestShows.PrintCommand.CanExecute(null));

        viewModel.SelectedDate = Tomorrow;
        gate.SetResult();
        await opening;
        await viewModel.PendingLoad;

        Assert.False(viewModel.GuestShows.IsOpen);
        Assert.Null(viewModel.GuestShows.CurrentDocument);
        Assert.Empty(viewModel.GuestShows.PreviewPages);
        Assert.All(harness.Images.Created.Where(image => !ReferenceEquals(image, viewModel.Preview.PageImage)), image => Assert.True(image.IsDisposed)); // the Passdown preview's own page stays
    }

    [Theory]
    [InlineData(ShowScheduleState.NoShows, "No shows are scheduled for Friday, August 21, 2026")]
    [InlineData(ShowScheduleState.ParkClosed, "The park is closed on Friday, August 21, 2026")]
    [InlineData(ShowScheduleState.NotPublished, "is not published yet")]
    [InlineData(ShowScheduleState.NotChecked, "hasn't been checked yet")]
    [InlineData(ShowScheduleState.CouldNotCheck, "couldn't be checked")]
    public async Task DatesWithoutAVerifiedSchedule_ExplainWhy_AndOfferNothingToPrint(ShowScheduleState state, string messagePart)
    {
        var (harness, viewModel) = await OpenAsync(arrange: h => h.Service.ShowSchedules[Today] = new ShowScheduleView(Today, state, [], false, null, null));

        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        var shows = viewModel.GuestShows;
        await shows.PendingGeneration;

        Assert.True(shows.IsOpen);
        Assert.Contains(messagePart, shows.UnavailableMessage);
        Assert.Null(shows.CurrentDocument);
        Assert.False(shows.HasDocument);
        Assert.False(shows.PrintCommand.CanExecute(null));
        Assert.False(shows.SavePdfCommand.CanExecute(null));
        Assert.DoesNotContain(harness.Rasterizer.Opened, bytes => System.Text.Encoding.Latin1.GetString(bytes).Contains("Show Schedule", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AStaleVerifiedSchedule_PrintsWithAnInAppCaution()
    {
        var (_, viewModel) = await OpenAsync(arrange: h => h.Service.ShowSchedules[Today] = Scheduled(Today, Bubbles) with { LastCheckFailed = true });

        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        await viewModel.GuestShows.PendingGeneration;

        Assert.NotNull(viewModel.GuestShows.CurrentDocument);
        Assert.StartsWith("The latest online check failed.", viewModel.GuestShows.Caution);
    }

    [Fact]
    public async Task WithoutAPreviewRenderer_PrintAndSaveStillWork_AndThePreviewSaysWhy()
    {
        var (harness, viewModel) = await OpenAsync(withRasterizer: false);

        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        var shows = viewModel.GuestShows;
        await shows.PendingGeneration;

        Assert.Empty(shows.PreviewPages);
        Assert.True(shows.ShowsPreviewPlaceholder);
        Assert.Contains("Print and Save PDF still use this show schedule", shows.PreviewPlaceholderText);
        await shows.SavePdfCommand.ExecuteAsync(null);
        Assert.Single(harness.Picker.Calls);
    }

    [Fact]
    public async Task Close_ReleasesThePreviewImages()
    {
        var (harness, viewModel) = await OpenAsync();
        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        await viewModel.GuestShows.PendingGeneration;
        Assert.NotEmpty(harness.Images.Created);

        viewModel.GuestShows.CloseCommand.Execute(null);

        Assert.False(viewModel.GuestShows.IsOpen);
        Assert.All(harness.Images.Created.Where(image => !ReferenceEquals(image, viewModel.Preview.PageImage)), image => Assert.True(image.IsDisposed)); // the Passdown preview's own page stays
    }

    [Fact]
    public async Task AMultiPagePrintout_PreviewsEveryPage_AndPrintsEveryPage()
    {
        var many = Enumerable.Range(1, 40)
            .Select(i => new ScheduledShow($"SHOW-030-{i:00000}", $"Synthetic Show {i:00}", $"Synthetic Venue {i:00}", [T(10 + (i % 10), i % 60), T(16, i % 60)]))
            .ToArray();
        var (harness, viewModel) = await OpenAsync(arrange: h => h.Service.ShowSchedules[Today] = Scheduled(Today, many));
        harness.Rasterizer.PageCountFor = bytes => GuestShowSchedulePdfGeneratorPageCount(bytes);

        await viewModel.OpenGuestShowsCommand.ExecuteAsync(null);
        var shows = viewModel.GuestShows;
        await shows.PendingGeneration;
        await shows.PrintCommand.ExecuteAsync(null);

        var pages = shows.CurrentDocument!.PageCount;
        Assert.True(pages > 1);
        Assert.Equal(pages, shows.PreviewPages.Count);
        Assert.Equal($"{pages} pages · US Letter", shows.PageSummary);
        Assert.Equal($"This date's shows don't fit on one page in readable text, so the schedule takes {pages} pages. Every show and time is included.", shows.PagesNotice);
        Assert.Equal(pages, Assert.Single(harness.Printer.Requests).PageCount);
        shows.CloseCommand.Execute(null);
        Assert.False(shows.HasPagesNotice); // belongs to that schedule only
    }

    [Fact]
    public async Task PrintShows_IsUnavailableUntilADateIsLoaded()
    {
        var harness = new Harness();
        harness.Service.LoadGate = new TaskCompletionSource<bool>();
        var viewModel = harness.Create();

        Assert.False(viewModel.OpenGuestShowsCommand.CanExecute(null));

        harness.Service.LoadGate.SetResult(true);
        await viewModel.PendingLoad;
        Assert.True(viewModel.OpenGuestShowsCommand.CanExecute(null));
    }

    // ---- Markup ---------------------------------------------------------------------------------------------

    [Fact]
    public void ShowsSection_OffersPrintShows_BesideTheSelectionTools()
    {
        var markup = Markup("src/Carowinds.Passdown.Desktop/Views/AssociateView.axaml");

        var tools = markup[markup.IndexOf("x:Name=\"ShowsSelectionTools\"", StringComparison.Ordinal)..];
        tools = tools[..tools.IndexOf("</WrapPanel>", StringComparison.Ordinal)];
        Assert.Contains("Content=\"Print Shows\"", tools);
        Assert.Contains("Command=\"{Binding OpenGuestShowsCommand}\"", tools);
        Assert.Contains("AutomationProperties.Name=\"Print Shows\"", tools);
    }

    [Fact]
    public void TheShellHostsThePrintShowsOverlay_WithAccessibleActions()
    {
        var shell = Markup("src/Carowinds.Passdown.Desktop/Views/MainWindow.axaml");
        Assert.Contains("IsVisible=\"{Binding Associate.GuestShows.IsOpen}\"", shell);
        Assert.Contains("<views:GuestShowsPrintView DataContext=\"{Binding Associate.GuestShows}\" />", shell);

        var dialog = Markup("src/Carowinds.Passdown.Desktop/Views/GuestShowsPrintView.axaml");
        Assert.Contains("Command=\"{Binding PrintCommand}\"", dialog);
        Assert.Contains("Command=\"{Binding SavePdfCommand}\"", dialog);
        Assert.Contains("Gesture=\"Escape\" Command=\"{Binding CloseCommand}\"", dialog);
        Assert.Contains("AutomationProperties.Name=\"Print the show schedule\"", dialog);
        Assert.Contains("AutomationProperties.Name=\"Save the show schedule as a PDF\"", dialog);
        Assert.Contains("AutomationProperties.Name=\"{Binding AccessibleName}\"", dialog); // each previewed page
        Assert.Contains("AutomationProperties.LiveSetting=\"Polite\"", dialog);
    }

    private static int GuestShowSchedulePdfGeneratorPageCount(byte[] bytes) => Math.Max(1,
        Regex.Matches(System.Text.Encoding.Latin1.GetString(bytes), @"/Type\s*/Page(?![s\w])").Count);

    private static string Markup(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return Regex.Replace(File.ReadAllText(candidate), "<!--.*?-->", string.Empty, RegexOptions.Singleline);
            }
        }

        throw new FileNotFoundException(relativePath);
    }
}
