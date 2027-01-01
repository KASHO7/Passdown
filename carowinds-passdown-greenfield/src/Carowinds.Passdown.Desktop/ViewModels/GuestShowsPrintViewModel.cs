using System.Collections.ObjectModel;
using Avalonia.Media;
using Carowinds.Passdown.Application.PdfOutput;
using Carowinds.Passdown.Application.Shows;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Documents.Shows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>Phase 41A: one rendered page of the guest Shows printout, as shown in its preview.</summary>
public sealed record GuestShowsPreviewPage(IImage Image, double DisplayWidth, double DisplayHeight, string AccessibleName);

/// <summary>
/// Phase 41A (docs/phase41a-guest-shows-printing.md): the Print Shows overlay opened from Passdown → Shows. It prints
/// or saves only the guest Shows schedule for the open Passdown date.
/// <para>
/// <b>One document.</b> Opening captures the date's official schedule (the workspace's already-loaded
/// <see cref="ShowScheduleView"/> — never a network call, never a second fetcher), builds the guest model and
/// generates the PDF once off the UI thread. The preview shows that PDF's own pages rendered by PDFium; Print and Save
/// PDF hand on exactly those bytes, so what is previewed is what prints and saves.
/// </para>
/// <para>
/// <b>Read-only.</b> Nothing here writes the draft, the database, History or any preference; changing the Passdown date
/// closes the overlay (and discards a generation still in flight), so another date's schedule is never offered.
/// A date with no verified schedule shows why, and nothing can be printed.
/// </para>
/// </summary>
public sealed partial class GuestShowsPrintViewModel : ObservableObject, IDisposable
{
    /// <summary>Preview pages are rendered at this many pixels per PDF point (≈ 126 dpi): sharp at 100–200 % display scaling, ~6 MB a page.</summary>
    public const double PreviewPixelsPerPoint = 1.75;

    /// <summary>On-screen width of a previewed page, in device-independent pixels.</summary>
    public const double PreviewPageWidth = 560;

    public const string SaveDialogTitle = "Save Show Schedule PDF";

    private readonly Func<ShowScheduleView?> _captureSchedule;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly IGuestShowSchedulePdfGenerator _generator;
    private readonly IPdfRasterizer? _rasterizer;
    private readonly IPdfPageImageFactory _imageFactory;
    private readonly IPdfPrintService _printService;
    private readonly IPdfSaveFilePicker _savePicker;
    private readonly IPreviewWorkScheduler _scheduler;
    private readonly ILogger? _logger;

    private GuestShowSchedulePdf? _document;
    private GuestShowScheduleDocumentModel? _model;
    private int _generation;

    public GuestShowsPrintViewModel(
        Func<ShowScheduleView?> captureSchedule,
        Func<DateTimeOffset> utcNow,
        IGuestShowSchedulePdfGenerator generator,
        IPdfRasterizer? rasterizer,
        IPdfPageImageFactory? imageFactory,
        IPdfPrintService printService,
        IPdfSaveFilePicker savePicker,
        IPreviewWorkScheduler? scheduler = null,
        ILogger? logger = null)
    {
        _captureSchedule = captureSchedule ?? throw new ArgumentNullException(nameof(captureSchedule));
        _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
        _generator = generator ?? throw new ArgumentNullException(nameof(generator));
        _rasterizer = rasterizer;
        _imageFactory = imageFactory ?? new AvaloniaPdfPageImageFactory();
        _printService = printService ?? throw new ArgumentNullException(nameof(printService));
        _savePicker = savePicker ?? throw new ArgumentNullException(nameof(savePicker));
        _scheduler = scheduler ?? new ThreadPoolPreviewWorkScheduler();
        _logger = logger;
    }

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    /// <summary>"Saturday, December 12, 2026" — the open Passdown date the printout is for.</summary>
    [ObservableProperty]
    public partial string DateText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPreviewPlaceholder))]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    [NotifyCanExecuteChangedFor(nameof(SavePdfCommand))]
    public partial bool IsGenerating { get; private set; }

    /// <summary>Why there is nothing to print (no shows, park closed, not published, not checked …), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnavailableMessage))]
    [NotifyPropertyChangedFor(nameof(ShowsPreviewPlaceholder))]
    public partial string? UnavailableMessage { get; private set; }

    public bool HasUnavailableMessage => UnavailableMessage is not null;

    /// <summary>In-app guidance only, never printed: verified data kept after a failed check, or a past date.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCaution))]
    public partial string? Caution { get; private set; }

    public bool HasCaution => Caution is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocument))]
    [NotifyPropertyChangedFor(nameof(ShowsPreviewPlaceholder))]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    [NotifyCanExecuteChangedFor(nameof(SavePdfCommand))]
    public partial string? PageSummary { get; private set; }

    public bool HasDocument => _document is not null;

    /// <summary>RC.19 Stage 8, in-app only: why this schedule takes more than one page, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPagesNotice))]
    public partial string? PagesNotice { get; private set; }

    public bool HasPagesNotice => PagesNotice is not null;

    public ObservableCollection<GuestShowsPreviewPage> PreviewPages { get; } = [];

    /// <summary>A line shown in place of the pages: "Preparing…", a preview that could not be drawn, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPreviewPlaceholder))]
    public partial string? PreviewPlaceholderText { get; private set; }

    public bool ShowsPreviewPlaceholder => PreviewPlaceholderText is not null && !HasUnavailableMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string? StatusMessage { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    public bool HasStatusMessage => StatusMessage is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    [NotifyCanExecuteChangedFor(nameof(SavePdfCommand))]
    public partial bool IsBusy { get; private set; }

    public bool IsPrintSupported => _printService.IsSupported;

    public string PrintHelpText => _printService.IsSupported
        ? "Opens the Windows print dialog for this show schedule."
        : "Printing is available on Windows. Use Save PDF instead.";

    /// <summary>The document Print and Save PDF use (exposed for tests).</summary>
    public GuestShowSchedulePdf? CurrentDocument => _document;

    /// <summary>What the current document prints (exposed for tests).</summary>
    public GuestShowScheduleDocumentModel? CurrentModel => _document is null ? null : _model;

    /// <summary>The generation started by the latest <see cref="OpenAsync"/> (exposed for tests).</summary>
    public Task PendingGeneration { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Opens the overlay for the open Passdown date and prepares its guest schedule. Reads only the already-loaded
    /// official schedule; never retrieves, saves or changes the date.
    /// </summary>
    public Task OpenAsync()
    {
        var generation = ++_generation;
        ResetDocument();
        StatusMessage = null;
        StatusIsError = false;
        Caution = null;
        UnavailableMessage = null;
        IsOpen = true;

        var schedule = _captureSchedule();
        if (schedule is null)
        {
            DateText = string.Empty;
            UnavailableMessage = "Open a Passdown date first, then print its shows.";
            return PendingGeneration = Task.CompletedTask;
        }

        var plan = GuestShowScheduleBuilder.Build(schedule, _utcNow());
        DateText = plan.DateText;
        Caution = plan.Caution;
        if (plan.Document is not { } model)
        {
            UnavailableMessage = plan.Message;
            return PendingGeneration = Task.CompletedTask;
        }

        return PendingGeneration = GenerateAsync(model, generation);
    }

    private async Task GenerateAsync(GuestShowScheduleDocumentModel model, int generation)
    {
        IsGenerating = true;
        PreviewPlaceholderText = "Preparing the show schedule…";
        try
        {
            var (document, pages, previewFailed) = await _scheduler.Run(() => GenerateAndRender(model)).ConfigureAwait(true);
            if (generation != _generation || !IsOpen)
            {
                DisposePages(pages); // closed or reopened meanwhile — this result belongs to nobody.
                return;
            }

            _model = model;
            _document = document;
            foreach (var page in pages)
            {
                PreviewPages.Add(page);
            }

            PagesNotice = document.PageCount == 1 ? null
                : $"This date's shows don't fit on one page in readable text, so the schedule takes {document.PageCount} pages. Every show and time is included.";
            PageSummary = document.PageCount == 1 ? "1 page · US Letter" : $"{document.PageCount} pages · US Letter";
            PreviewPlaceholderText = previewFailed || pages.Count == 0
                ? "The preview isn't available on this computer. Print and Save PDF still use this show schedule."
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (generation != _generation)
            {
                return;
            }

            _logger?.LogError(ex, "Creating the guest show schedule PDF failed.");
            PreviewPlaceholderText = null;
            SetStatus("The show schedule could not be created. Try again.", isError: true);
        }
        finally
        {
            if (generation == _generation)
            {
                IsGenerating = false;
            }
        }
    }

    private (GuestShowSchedulePdf Document, List<GuestShowsPreviewPage> Pages, bool PreviewFailed) GenerateAndRender(GuestShowScheduleDocumentModel model)
    {
        var document = _generator.Generate(model);
        var pages = new List<GuestShowsPreviewPage>();
        if (_rasterizer is null)
        {
            return (document, pages, true);
        }

        try
        {
            using var raster = _rasterizer.Open(document.Bytes);
            for (var index = 0; index < raster.PageCount; index++)
            {
                var size = raster.GetPageSize(index);
                var image = _imageFactory.Render(raster, index, PreviewPixelsPerPoint);
                var height = size.WidthPoints > 0 ? PreviewPageWidth * size.HeightPoints / size.WidthPoints : PreviewPageWidth * 11 / 8.5;
                pages.Add(new GuestShowsPreviewPage(image, PreviewPageWidth, height, $"Show schedule preview, page {index + 1} of {raster.PageCount}"));
            }

            return (document, pages, false);
        }
        catch (Exception ex) when (ex is PdfRasterizationException or InvalidOperationException or ObjectDisposedException)
        {
            _logger?.LogWarning(ex, "The guest show schedule preview could not be rendered; Print and Save PDF remain available.");
            DisposePages(pages);
            return (document, [], true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task PrintAsync()
    {
        if (_document is not { } document)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = null;
        try
        {
            var result = await _printService.PrintAsync(new PdfPrintRequest(document.Bytes, GuestShowScheduleBuilder.PrintDocumentName(document.Date), document.PageCount)).ConfigureAwait(true);
            switch (result.Outcome)
            {
                case PdfPrintOutcome.Printed:
                    SetStatus(result.PrinterName is { Length: > 0 } printer ? $"Sent to {printer}." : "Sent to the printer.", isError: false);
                    break;
                case PdfPrintOutcome.Cancelled:
                    break;
                default:
                    SetStatus(result.Message ?? "Printing failed. Try again.", isError: true);
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Printing the guest show schedule failed unexpectedly.");
            SetStatus("Printing failed. Try again.", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task SavePdfAsync()
    {
        if (_document is not { } document)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = null;
        try
        {
            var result = await _savePicker.SaveAsync(document.Bytes, GuestShowScheduleBuilder.SuggestedFileName(document.Date), SaveDialogTitle).ConfigureAwait(true);
            switch (result.Outcome)
            {
                case PdfSaveOutcome.Saved:
                    SetStatus("Show schedule PDF saved.", isError: false);
                    break;
                case PdfSaveOutcome.Cancelled:
                    break;
                default:
                    SetStatus(result.ErrorMessage ?? "The PDF could not be saved. Try again.", isError: true);
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Saving the guest show schedule PDF failed unexpectedly.");
            SetStatus("The PDF could not be saved. Try again.", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanExport() => HasDocument && !IsGenerating && !IsBusy;

    [RelayCommand]
    private void Close()
    {
        _generation++; // a generation still in flight is discarded when it finishes.
        IsOpen = false;
        ResetDocument();
        StatusMessage = null;
        IsGenerating = false;
    }

    /// <summary>The Passdown date changed: an open printout belongs to the previous date, so it closes.</summary>
    public void NotifyDateChanged()
    {
        if (IsOpen)
        {
            Close();
        }
    }

    public void Dispose() => ResetDocument();

    private void ResetDocument()
    {
        _document = null;
        _model = null;
        var pages = PreviewPages.ToList();
        PreviewPages.Clear();
        DisposePages(pages);
        PageSummary = null;
        PagesNotice = null;
        PreviewPlaceholderText = null;
    }

    private static void DisposePages(IEnumerable<GuestShowsPreviewPage> pages)
    {
        foreach (var page in pages)
        {
            (page.Image as IDisposable)?.Dispose();
        }
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        StatusIsError = isError;
    }
}
