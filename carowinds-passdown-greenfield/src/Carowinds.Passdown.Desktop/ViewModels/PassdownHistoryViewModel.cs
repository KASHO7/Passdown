using System.Security.Cryptography;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.History;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 9D's read-only Passdown History screen state. Owns its own selection independently of
/// <see cref="AssociateViewModel.SelectedDate"/> (spec Part O/T) — nothing here ever touches
/// <see cref="AssociateViewModel"/>, and every value shown comes from <see cref="IPassdownHistoryService"/>
/// resolving <see cref="Persistence.FinalizedPassdown.SnapshotJson"/>, never the current Associate draft
/// or catalog tables (spec Part D). There is deliberately no edit/save/delete/finalize/refresh command
/// anywhere on this type (spec Part E). Finalized versions of other computers stand beside the record of their date
/// (docs/finalized-history-preservation.md); the only thing that can be written here is their "Reviewed" mark.
/// </summary>
public partial class PassdownHistoryViewModel : ViewModelBase
{
    private readonly IPassdownHistoryService _historyService;
    private readonly IFinalizedPassdownPdfRetrievalService _pdfRetrievalService;
    private readonly IPdfSaveFilePicker _pdfSavePicker;
    private readonly IFinalizedPdfLauncher _pdfLauncher;
    private readonly IFinalizedVersionReviewService? _versionReviews;
    private readonly IHistoryFolderCheckService? _folderCheck;
    private HistoryFolderReport? _folderReport;
    private readonly ILogger<PassdownHistoryViewModel>? _logger;

    private IReadOnlyList<PassdownHistorySummaryPresentation> _allItems = [];
    private IReadOnlyList<FinalizedPassdownSummary> _records = [];
    private FinalizedVersionOverview? _overview;
    private bool _isReplacingItems;

    /// <summary>What the page shows while its rows are replaced and nothing is selected for a moment. Hiding it, even for that moment, would take the keyboard focus from its buttons.</summary>
    private (bool HasSelection, string? MarkText)? _held;
    private int _detailLoadVersion;

    /// <summary>Whose text <see cref="SelectedDetail"/> is, null for the record in History. The PDF actions go by this.</summary>
    private FinalizedVersionReview? _shownReview;
    private Task _pendingLoad = Task.CompletedTask;
    private Task _pendingDetailLoad = Task.CompletedTask;
    private Task _pendingSelectByDate = Task.CompletedTask;

    /// <summary>The finalized records the current search and filters show (all of them when nothing narrows the list), newest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFilteredEmptyState))]
    [NotifyPropertyChangedFor(nameof(RecordCountText))]
    public partial IReadOnlyList<PassdownHistorySummaryPresentation> HistoryItems { get; set; } = [];

    /// <summary>
    /// Phase 35F: the search box. Matches each record's own metadata only — its date (long, short and numeric
    /// forms), finalized time, origin and PDF availability — so searching never opens a stored snapshot and never
    /// reads anything but the already-loaded list. Every word must match.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>Phase 35F: the record-type segment — all records, or only Scheduled / Recovery / Manual finalizations.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    [NotifyPropertyChangedFor(nameof(IsAllOriginsSelected))]
    [NotifyPropertyChangedFor(nameof(IsScheduledSelected))]
    [NotifyPropertyChangedFor(nameof(IsRecoverySelected))]
    [NotifyPropertyChangedFor(nameof(IsManualSelected))]
    public partial FinalizationOrigin? OriginFilter { get; set; }

    /// <summary>Phase 35F: the Year filter — "All years" or one of the years that have finalized records.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial HistoryYearOption YearFilter { get; set; } = HistoryYearOption.AllYears;

    /// <summary>Phase 35F: "All years" plus each year that has at least one finalized record, newest first.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<HistoryYearOption> YearOptions { get; set; } = [HistoryYearOption.AllYears];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial PassdownHistorySummaryPresentation? SelectedItem { get; set; }

    /// <summary>What can be chosen for the selected date, the record in History first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowVersions))]
    [NotifyPropertyChangedFor(nameof(VersionsTitle))]
    public partial IReadOnlyList<FinalizedVersionPresentation> Versions { get; set; } = [];

    /// <summary>The version of the selected date whose text and PDF the page shows; the record in History unless another one was chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PdfStatusText))]
    [NotifyPropertyChangedFor(nameof(MarkText))]
    public partial FinalizedVersionPresentation? SelectedVersion { get; set; }

    /// <summary>How many versions need a look; null when no version of another computer is kept.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowReviewCount))]
    [NotifyPropertyChangedFor(nameof(ShowOnlyToReviewText))]
    public partial FinalizedReviewCountPresentation? ReviewCount { get; set; }

    /// <summary>Narrows the list to the dates with other versions, or to those with versions to review.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    [NotifyPropertyChangedFor(nameof(IsAllOriginsSelected))]
    [NotifyPropertyChangedFor(nameof(IsOtherVersionsSelected))]
    [NotifyPropertyChangedFor(nameof(ShowReviewCount))]
    [NotifyPropertyChangedFor(nameof(ShowOnlyToReviewText))]
    public partial HistoryVersionFilter VersionFilter { get; set; }

    /// <summary>A second press while the first is being stored does nothing.</summary>
    [ObservableProperty]
    public partial bool IsMarking { get; set; }

    /// <summary>The result of the last mark, when it is not simply visible.</summary>
    [ObservableProperty]
    public partial string? ReviewMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSnapshot))]
    [NotifyPropertyChangedFor(nameof(PdfStatusText))]
    [NotifyCanExecuteChangedFor(nameof(OpenFinalPdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(SavePdfCopyCommand))]
    public partial PassdownHistoryDetail? SelectedDetail { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowFilteredEmptyState))]
    public partial bool IsLoadingList { get; set; }

    /// <summary>Until the chosen version is loaded, <see cref="SelectedDetail"/> is still the one before: no PDF can be opened or saved then.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenFinalPdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(SavePdfCopyCommand))]
    public partial bool IsLoadingDetail { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    public partial string? ListErrorMessage { get; set; }

    [ObservableProperty]
    public partial string? DetailErrorMessage { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenFinalPdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(SavePdfCopyCommand))]
    public partial bool IsOpeningPdf { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenFinalPdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(SavePdfCopyCommand))]
    public partial bool IsSavingPdf { get; set; }

    [ObservableProperty]
    public partial string? PdfActionMessage { get; set; }

    public PassdownHistoryViewModel(
        IPassdownHistoryService historyService,
        IFinalizedPassdownPdfRetrievalService pdfRetrievalService,
        ILogger<PassdownHistoryViewModel>? logger = null,
        IPdfSaveFilePicker? pdfSavePicker = null,
        IFinalizedPdfLauncher? pdfLauncher = null,
        IFinalizedVersionReviewService? versionReviews = null,
        IPersonalSyncCoordinator? syncCoordinator = null,
        IUiDispatcher? uiDispatcher = null,
        IHistoryFolderCheckService? folderCheck = null,
        OfficialHistoryViewModel? official = null)
    {
        ArgumentNullException.ThrowIfNull(historyService);
        ArgumentNullException.ThrowIfNull(pdfRetrievalService);

        _historyService = historyService;
        _pdfRetrievalService = pdfRetrievalService;
        _logger = logger;
        _pdfSavePicker = pdfSavePicker ?? new UnavailablePdfSaveFilePicker();
        _pdfLauncher = pdfLauncher ?? new UnavailableFinalizedPdfLauncher();

        _versionReviews = versionReviews;
        Official = official;
        if (official is not null)
        {
            official.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(OfficialHistoryViewModel.Section))
                {
                    OnPropertyChanged(nameof(ShowPassdowns));
                }
            };
        }

        // Like Settings: this view model lives as long as the coordinator, and a pass can end on another thread.
        if (syncCoordinator is not null)
        {
            var dispatcher = uiDispatcher ?? new AvaloniaUiDispatcher();
            syncCoordinator.StatusChanged += (_, status) =>
            {
                if (!status.IsSyncRunning)
                {
                    dispatcher.Post(Refresh);
                }
            };
        }

        _folderCheck = folderCheck;
        if (folderCheck is not null)
        {
            var dispatcher = uiDispatcher ?? new AvaloniaUiDispatcher();
            folderCheck.Changed += (_, _) => dispatcher.Post(() => PendingFolderRefresh = RefreshFolderCheckAsync());
        }

        _pendingLoad = LoadHistoryAsync();
        PendingFolderRefresh = RefreshFolderCheckAsync();
    }

    /// <summary>RC.19 Stage 6: the other lists of History; they share nothing with the finalized records but the page.</summary>
    public OfficialHistoryViewModel? Official { get; }

    public bool ShowPassdowns => Official?.IsPassdowns ?? true;

    /// <summary>One quiet line about the finalized files in the sync folder; null unless a problem there is counted.</summary>
    [ObservableProperty]
    public partial string? FolderProblemText { get; set; }

    /// <summary>What is wrong with the files of the selected date in the sync folder. It says nothing against the record shown here.</summary>
    [ObservableProperty]
    public partial string? SelectedFolderProblemText { get; set; }

    /// <summary>The shell shows Settings at the list of these problems.</summary>
    public event EventHandler? FolderDetailsRequested;

    internal Task PendingFolderRefresh { get; private set; } = Task.CompletedTask;

    [RelayCommand]
    private void OpenFolderDetails() => FolderDetailsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>On its own: neither the records nor their versions wait for it.</summary>
    private async Task RefreshFolderCheckAsync()
    {
        if (_folderCheck is not null)
        {
            _folderReport = await _folderCheck.GetReportAsync().ConfigureAwait(true); // never throws
            FolderProblemText = HistoryFolderCheckPresentation.HistoryLine(_folderReport);
            ShowFolderProblemOfSelection();
        }
    }

    private void ShowFolderProblemOfSelection() =>
        SelectedFolderProblemText = _folderReport is { } report && SelectedItem?.PassdownDate is { } date ? HistoryFolderCheckPresentation.DateNote(report, date) : null;

    /// <summary>
    /// Reads the records and the other versions again: when History is shown, after every sync and after a mark. What is selected, searched and
    /// filtered stays, and without a change the rows aren't replaced.
    /// </summary>
    public void Refresh()
    {
        _pendingLoad = RefreshAfterAsync(_pendingLoad);
        PendingFolderRefresh = RefreshFolderCheckAsync();
        Official?.Refresh();
        Official?.ShowDay(SelectedItem?.PassdownDate);
    }

    private async Task RefreshAfterAsync(Task earlier)
    {
        await earlier.ConfigureAwait(true); // it never throws, see LoadHistoryAsync
        await LoadHistoryAsync().ConfigureAwait(true);
    }

    /// <summary>Whether any finalized record exists at all (whatever the search and filters show).</summary>
    public bool HasHistory => _allItems.Count > 0;

    /// <summary>Phase 35F: records exist, but none match the current search or filters.</summary>
    public bool ShowFilteredEmptyState => !IsLoadingList && HasHistory && HistoryItems.Count == 0;

    /// <summary>Phase 35F: whether the search, record type or year narrows the list (drives Clear filters).</summary>
    public bool HasActiveFilters => !string.IsNullOrWhiteSpace(SearchText) || OriginFilter is not null || YearFilter?.Year is not null || VersionFilter != HistoryVersionFilter.None;

    /// <summary>Phase 35F: "1 record" / "17 records" — how many records the list shows.</summary>
    public string RecordCountText
    {
        get
        {
            var waiting = HistoryItems.Count(item => item.IsWaiting);
            var records = HistoryItems.Count(item => item.HasRecord);
            var neither = HistoryItems.Count - records - waiting; // the record number of its versions is taken
            return (records == 1 ? "1 record" : $"{records} records") + (waiting == 0 ? string.Empty : $" · {waiting} waiting") + (neither == 0 ? string.Empty : $" · {neither} not in History");
        }
    }

    public bool IsAllOriginsSelected => OriginFilter is null && VersionFilter == HistoryVersionFilter.None;

    public bool IsOtherVersionsSelected => VersionFilter != HistoryVersionFilter.None;

    /// <summary>Offered only when there is something to find, also when nothing of it is to be reviewed.</summary>
    public bool HasOtherVersions => _allItems.Any(item => item.HasOtherVersions);

    public bool ShowReviewCount => ReviewCount?.NeedsAttention == true || VersionFilter == HistoryVersionFilter.ToReview;

    /// <summary>Null when the count isn't known: there is nothing to narrow the list to.</summary>
    public string? ShowOnlyToReviewText =>
        VersionFilter == HistoryVersionFilter.ToReview ? "Show all" : ReviewCount == FinalizedReviewCountPresentation.Unknown ? null : "Show only these";

    public bool ShowVersions => Versions.Any(version => !version.IsRecordInHistory);

    public string VersionsTitle => Versions.Count == 1 ? Versions[0].Review is { IsFromThisComputer: true } ? "Earlier version from this computer" : "Version from another computer" : $"Versions of this date · {Versions.Count}";

    /// <summary>What is known of the shown version's PDF. A stored PDF that turns out not to be the declared one when it is read is not "available".</summary>
    public string? PdfStatusText => SelectedVersion is { IsRecordInHistory: false, HasPdf: true } && SelectedDetail is { Summary.HasFrozenPdf: false } && !IsLoadingDetail
        ? "PDF not verified"
        : SelectedVersion?.PdfStatusText;

    public bool IsScheduledSelected => OriginFilter == FinalizationOrigin.Scheduled;

    public bool IsRecoverySelected => OriginFilter == FinalizationOrigin.Recovery;

    public bool IsManualSelected => OriginFilter == FinalizationOrigin.Manual;

    /// <summary>Phase 35F: Manual finalizations are rare; their segment is offered only when such a record exists.</summary>
    public bool HasManualRecords => _allItems.Any(item => item.OriginText == nameof(FinalizationOrigin.Manual));

    public bool HasSelection => _held?.HasSelection ?? SelectedItem is not null;

    public bool HasSnapshot => SelectedDetail?.Snapshot is not null;

    /// <summary>Spec Part G: the concise empty state, shown only once loading has finished and nothing failed.</summary>
    public bool ShowEmptyState => !IsLoadingList && !HasHistory && string.IsNullOrEmpty(ListErrorMessage);

    /// <summary>The in-flight (or most recently finished) history list load, so a test can await it deterministically instead of racing the constructor's fire-and-forget load.</summary>
    public Task PendingLoad => _pendingLoad;

    /// <summary>The in-flight (or most recently finished) detail load triggered by <see cref="SelectedItem"/> changing.</summary>
    public Task PendingDetailLoad => _pendingDetailLoad;

    /// <summary>The in-flight (or most recently finished) call started by <see cref="SelectByDateAsync"/>, so a test can await it deterministically.</summary>
    public Task PendingSelectByDate => _pendingSelectByDate;

    /// <summary>
    /// Phase 12D Part I/J/K: the clean date-based seam <see cref="MainViewModel"/> uses to preselect a
    /// finalized record when the Operations Calendar explicitly routes here for a specific date —
    /// never constructed/searched from outside this type, and never used for plain top-level History
    /// navigation (which must preserve whatever was already selected). Waits for the list load first so
    /// a match can actually be found even if this is called before <see cref="LoadHistoryAsync"/>
    /// finishes; if no matching row exists, History simply opens with its current selection untouched —
    /// never a crash, and never a fabricated selection.
    /// </summary>
    public Task SelectByDateAsync(DateOnly date) => _pendingSelectByDate = SelectByDateCoreAsync(date);

    private async Task SelectByDateCoreAsync(DateOnly date)
    {
        Official?.ShowCommand.Execute(HistorySection.Passdowns); // a finalized record was asked for
        await PendingLoad.ConfigureAwait(true);
        var match = _allItems.FirstOrDefault(item => item.PassdownDate == date);
        if (match is not null)
        {
            // Phase 35F: a search or filter must never hide the record the Calendar asked for.
            if (!HistoryItems.Contains(match))
            {
                ClearFilters();
            }

            SelectedItem = match;
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilters();

    partial void OnOriginFilterChanged(FinalizationOrigin? value) => ApplyFilters();

    partial void OnYearFilterChanged(HistoryYearOption value) => ApplyFilters();

    partial void OnVersionFilterChanged(HistoryVersionFilter value) => ApplyFilters();

    /// <summary>The segments exclude each other, "Other versions" included.</summary>
    [RelayCommand]
    private void SetOriginFilter(FinalizationOrigin? origin)
    {
        VersionFilter = HistoryVersionFilter.None;
        OriginFilter = origin;
    }

    [RelayCommand]
    private void ShowOtherVersions()
    {
        OriginFilter = null;
        VersionFilter = HistoryVersionFilter.All;
    }

    /// <summary>The count is about all dates, so the other filters are taken away: they could hide what it counts.</summary>
    [RelayCommand]
    private void ToggleOnlyToReview()
    {
        var next = VersionFilter == HistoryVersionFilter.ToReview ? HistoryVersionFilter.None : HistoryVersionFilter.ToReview;
        ClearFilters();
        VersionFilter = next;
    }

    /// <summary>Phase 35F: clears the search, record type and year at once.</summary>
    [RelayCommand]
    private void ClearFilters()
    {
        SearchText = string.Empty;
        OriginFilter = null;
        YearFilter = HistoryYearOption.AllYears;
        VersionFilter = HistoryVersionFilter.None;
    }

    /// <summary>
    /// Phase 35F: narrows the loaded records in memory (newest first is kept). A selected record that the
    /// filters now hide is deselected rather than shown beside a list that no longer contains it. Nothing is
    /// read from storage and no record changes.
    /// </summary>
    private void ApplyFilters()
    {
        if (!_isReplacingItems) // otherwise the year list just let go of its choice; the filters are applied after it
        {
            ReplaceItems(_allItems);
        }
    }

    private void SetFilteredItems(DateOnly? selectedDate)
    {
        IEnumerable<PassdownHistorySummaryPresentation> filtered = _allItems;
        if (OriginFilter is { } origin)
        {
            filtered = filtered.Where(item => item.OriginText == origin.ToString());
        }

        // The selected date stays: marking its last version must not take the page, and with it the way back, away.
        filtered = VersionFilter switch
        {
            HistoryVersionFilter.All => filtered.Where(item => item.HasOtherVersions),
            HistoryVersionFilter.ToReview => filtered.Where(item => item.ToReviewCount > 0 || (item.HasOtherVersions && item.PassdownDate == selectedDate)),
            _ => filtered,
        };

        if (YearFilter.Year is { } year)
        {
            filtered = filtered.Where(item => item.PassdownDate.Year == year);
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var terms = SearchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            filtered = filtered.Where(item => terms.All(term => item.SearchKey.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        HistoryItems = filtered.ToList();
    }

    /// <summary>Never throws. The first load shows progress and, if it fails, an empty list; a later one that fails leaves what is shown.</summary>
    private async Task LoadHistoryAsync()
    {
        var isFirst = !_isLoaded;
        IsLoadingList = isFirst;
        try
        {
            var records = await _historyService.ListAsync().ConfigureAwait(true);
            var isKnown = true;
            var overview = _overview;
            if (_versionReviews is not null)
            {
                try
                {
                    overview = await _versionReviews.GetOverviewAsync().ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "Failed to read the finalized versions of other computers.");
                    isKnown = false; // the versions read before stay in the list, but no number is given
                }
            }

            ListErrorMessage = null;
            if (isFirst || !records.SequenceEqual(_records) || !Rows(overview).SequenceEqual(Rows(_overview)))
            {
                (_records, _overview) = (records, overview);
                ReplaceItems(PassdownHistorySummaryPresentation.BuildAll(records, overview));
            }

            _isLoaded = true;
            ReviewCount = !isKnown ? FinalizedReviewCountPresentation.Unknown : overview is null ? null : FinalizedReviewCountPresentation.Build(overview);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to load finalized-passdown history.");
            if (isFirst)
            {
                ListErrorMessage = "History could not be loaded right now. Try again later.";
                ReplaceItems([]);
            }

            if (_versionReviews is not null)
            {
                ReviewCount = FinalizedReviewCountPresentation.Unknown;
            }
        }
        finally
        {
            IsLoadingList = false;
        }
    }

    private bool _isLoaded;

    /// <summary>A row names its version, mark, PDF state and the record it is compared with, so equal rows have equal differences.</summary>
    private static IEnumerable<FinalizedVersionReviewRow> Rows(FinalizedVersionOverview? overview) => (overview?.Versions ?? []).Select(version => version.Row);

    /// <summary>Puts new or otherwise filtered rows in place of the old ones and keeps the selected date and version while the date is among them. Its page is loaded again only if that version changed.</summary>
    private void ReplaceItems(IReadOnlyList<PassdownHistorySummaryPresentation> items)
    {
        var (date, version) = (SelectedItem?.PassdownDate, SelectedVersion);
        _held = (HasSelection, MarkText);
        _isReplacingItems = true;
        try
        {
            SetAllItems(items, date);
            SelectedItem = HistoryItems.FirstOrDefault(item => item.PassdownDate == date); // the list lets go of its selection when its rows are replaced
            ShowVersionsOf(SelectedItem, version?.Review?.VersionId);
        }
        finally
        {
            _isReplacingItems = false;
            _held = null;
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(MarkText));
        }

        if (!IsSamePage(version, SelectedVersion))
        {
            _pendingDetailLoad = LoadDetailAsync(SelectedVersion);
        }
    }

    /// <summary>A mark changes nothing of a version's text and PDF.</summary>
    private static bool IsSamePage(FinalizedVersionPresentation? before, FinalizedVersionPresentation? after) =>
        before is null || after is null
            ? before is null && after is null
            : before.Review?.VersionId == after.Review?.VersionId && before.HeaderText == after.HeaderText && before.PdfStatusText == after.PdfStatusText;

    private void SetAllItems(IReadOnlyList<PassdownHistorySummaryPresentation> items, DateOnly? selectedDate)
    {
        _allItems = items;
        List<HistoryYearOption> years = [HistoryYearOption.AllYears, .. items.Select(item => item.PassdownDate.Year).Distinct().OrderDescending().Select(HistoryYearOption.For)];
        if (!years.SequenceEqual(YearOptions))
        {
            var chosen = YearFilter;
            YearOptions = years;
            YearFilter = years.Contains(chosen) ? chosen : HistoryYearOption.AllYears;
        }

        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(HasManualRecords));
        OnPropertyChanged(nameof(HasOtherVersions));
        SetFilteredItems(selectedDate);
    }

    /// <summary>
    /// Spec Part O: switching the History selection is entirely local to this view model — it never
    /// reads or writes <see cref="AssociateViewModel.SelectedDate"/> and never triggers any load on
    /// that type.
    /// </summary>
    partial void OnSelectedItemChanged(PassdownHistorySummaryPresentation? value)
    {
        if (_isReplacingItems)
        {
            return;
        }

        _isReplacingItems = true;
        ShowVersionsOf(value, versionId: null);
        _isReplacingItems = false;
        _pendingDetailLoad = LoadDetailAsync(SelectedVersion);
    }

    /// <summary>First the rows, then the choice: the list of versions gives up a choice that isn't among its rows.</summary>
    private void ShowVersionsOf(PassdownHistorySummaryPresentation? item, long? versionId)
    {
        SelectedVersion = null;
        Versions = item?.Versions ?? [];
        SelectedVersion = Versions.FirstOrDefault(version => version.Review?.VersionId == versionId) ?? Versions.FirstOrDefault();
        ShowFolderProblemOfSelection();
    }

    /// <summary>Another version of the same date was chosen. Null comes only from the list while its rows are replaced.</summary>
    partial void OnSelectedVersionChanged(FinalizedVersionPresentation? value)
    {
        if (!_isReplacingItems && value is not null)
        {
            _pendingDetailLoad = LoadDetailAsync(value);
        }
    }

    private async Task LoadDetailAsync(FinalizedVersionPresentation? shown)
    {
        var version = ++_detailLoadVersion;
        PdfActionMessage = null;
        ReviewMessage = null;
        _shownReview = shown?.Review;
        Official?.ShowDay(shown is null ? null : SelectedItem?.PassdownDate);

        if (shown is null || SelectedItem is not { } item)
        {
            IsLoadingDetail = false;
            SelectedDetail = null;
            DetailErrorMessage = null;
            return;
        }

        IsLoadingDetail = true;
        DetailErrorMessage = null;
        try
        {
            var detail = shown.Review is { } review && _versionReviews is not null
                ? await _versionReviews.GetAsync(review.VersionId).ConfigureAwait(true)
                : await _historyService.GetAsync(item.PassdownDate).ConfigureAwait(true);
            if (version != _detailLoadVersion)
            {
                return; // a newer selection was made before this one finished loading.
            }

            SelectedDetail = detail;
            DetailErrorMessage = detail is null
                ? "This finalized passdown could not be found."
                : detail.UnavailableReason;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to load finalized-passdown detail for {PassdownDate}.", item.PassdownDate);
            if (version == _detailLoadVersion)
            {
                SelectedDetail = null;
                DetailErrorMessage = "This finalized passdown could not be loaded. Try again.";
            }
        }
        finally
        {
            if (version == _detailLoadVersion)
            {
                IsLoadingDetail = false;
                OnPropertyChanged(nameof(PdfStatusText));
            }
        }
    }

    /// <summary>Null when the shown version isn't one that can be marked. One button for both ways, so that it keeps the keyboard focus.</summary>
    public string? MarkText => _held is { } held ? held.MarkText : SelectedVersion switch
    {
        { IsToReview: true } => "Mark as Reviewed",
        { IsReviewed: true } => "Mark as Not Reviewed",
        _ => null,
    };

    /// <summary>
    /// Stores the mark of the shown version and then shows what is stored, also after a failure: never a mark that isn't there. Only this
    /// version is marked, whatever is chosen meanwhile.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleReviewedAsync()
    {
        if (IsMarking || _versionReviews is null || MarkText is null || SelectedVersion?.Review is not { VersionId: var versionId, IsReviewed: var wasReviewed })
        {
            return;
        }

        var reviewed = !wasReviewed;
        IsMarking = true;
        ReviewMessage = null;
        string? failure = null;
        try
        {
            await _versionReviews.SetReviewedAsync(versionId, reviewed).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to store the review mark of a finalized version.");
            failure = "The mark could not be saved. Try again.";
        }

        Refresh();
        await PendingLoad.ConfigureAwait(true);
        if (ReviewCount == FinalizedReviewCountPresentation.Unknown)
        {
            failure = failure is null
                ? "The mark was saved, but History could not be read again. Open it again to see the mark."
                : "It is not certain whether the mark was saved. Open History again to check it.";
        }
        else if (failure is not null && _overview?.Versions.Any(version => version.VersionId == versionId && version.IsReviewed == reviewed) == true)
        {
            failure = null; // it was stored although a later step failed
        }

        IsMarking = false;
        if (SelectedVersion?.Review?.VersionId == versionId)
        {
            ReviewMessage = failure ?? (reviewed ? "Marked as reviewed on this computer." : "Marked as not reviewed.");
        }
    }

    /// <summary>The PDF of exactly what the page shows: of the record of the date, or of the one other version.</summary>
    private Task<FinalizedPassdownPdfRetrievalResult?> GetPdfAsync(DateOnly date, FinalizedVersionReview? review) =>
        review is not null && _versionReviews is not null ? _versionReviews.GetPdfAsync(review.VersionId) : _pdfRetrievalService.GetPdfAsync(date);

    /// <summary>Says something about a PDF only on the page it belongs to.</summary>
    private void ShowPdfMessage(int page, string? message)
    {
        if (page == _detailLoadVersion)
        {
            PdfActionMessage = message;
        }
    }

    /// <summary>Spec Part I: opens the exact stored PDF using only <see cref="IFinalizedPassdownPdfRetrievalService"/> — never regenerates it.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenFinalPdf))]
    private async Task OpenFinalPdfAsync()
    {
        if (IsLoadingDetail || SelectedDetail is not { Summary.HasFrozenPdf: true } detail)
        {
            return;
        }

        var (page, review) = (_detailLoadVersion, _shownReview);

        IsOpeningPdf = true;
        PdfActionMessage = null;
        try
        {
            var pdf = await GetPdfAsync(detail.Summary.PassdownDate, review).ConfigureAwait(true);
            if (!TryValidate(pdf, out var validationError))
            {
                ShowPdfMessage(page, validationError);
                return;
            }

            var result = await _pdfLauncher.OpenAsync(pdf!.PdfBytes, pdf.SuggestedFileName).ConfigureAwait(true);
            ShowPdfMessage(page, result.Outcome == PdfOpenOutcome.Opened ? null : (result.ErrorMessage ?? "The PDF could not be opened. Try again."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Open Final PDF failed unexpectedly for {PassdownDate}.", detail.Summary.PassdownDate);
            ShowPdfMessage(page, "The PDF could not be opened. Try again.");
        }
        finally
        {
            IsOpeningPdf = false;
        }
    }

    private bool CanOpenFinalPdf() => SelectedDetail?.Summary.HasFrozenPdf == true && !IsLoadingDetail && !IsOpeningPdf && !IsSavingPdf;

    /// <summary>Spec Part J: saves the exact stored PDF via the same native save-file picker the Associate screen's Create PDF action already uses — never regenerates it.</summary>
    [RelayCommand(CanExecute = nameof(CanSavePdfCopy))]
    private async Task SavePdfCopyAsync()
    {
        if (IsLoadingDetail || SelectedDetail is not { Summary.HasFrozenPdf: true } detail)
        {
            return;
        }

        var (page, review) = (_detailLoadVersion, _shownReview);

        IsSavingPdf = true;
        PdfActionMessage = null;
        try
        {
            var pdf = await GetPdfAsync(detail.Summary.PassdownDate, review).ConfigureAwait(true);
            if (!TryValidate(pdf, out var validationError))
            {
                ShowPdfMessage(page, validationError);
                return;
            }

            var saveResult = await _pdfSavePicker.SaveAsync(pdf!.PdfBytes, pdf.SuggestedFileName).ConfigureAwait(true);
            ShowPdfMessage(page, saveResult.Outcome switch
            {
                PdfSaveOutcome.Saved => "PDF saved.",
                PdfSaveOutcome.Cancelled => null,
                _ => saveResult.ErrorMessage ?? "The PDF could not be saved. Try again.",
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Save PDF Copy failed unexpectedly for {PassdownDate}.", detail.Summary.PassdownDate);
            ShowPdfMessage(page, "The PDF could not be saved. Try again.");
        }
        finally
        {
            IsSavingPdf = false;
        }
    }

    private bool CanSavePdfCopy() => SelectedDetail?.Summary.HasFrozenPdf == true && !IsLoadingDetail && !IsOpeningPdf && !IsSavingPdf;

    /// <summary>
    /// Spec Part U: never hands a caller PDF bytes that don't match the stored size/hash metadata — a
    /// support-facing signal that the row's stored metadata is inconsistent, rather than silently
    /// opening/saving something that might not be the exact frozen PDF. Never "repairs" the record.
    /// </summary>
    private bool TryValidate(FinalizedPassdownPdfRetrievalResult? pdf, out string? errorMessage)
    {
        if (pdf is null || pdf.PdfBytes.Length == 0)
        {
            errorMessage = "Exact historical PDF unavailable.";
            return false;
        }

        if (pdf.PdfBytes.LongLength != pdf.PdfSizeBytes)
        {
            _logger?.LogWarning(
                "Finalized PDF size mismatch: expected {ExpectedBytes} bytes, retrieved {ActualBytes}.",
                pdf.PdfSizeBytes, pdf.PdfBytes.LongLength);
            errorMessage = "This PDF's stored data looks inconsistent. Contact support.";
            return false;
        }

        var actualHash = Convert.ToHexStringLower(SHA256.HashData(pdf.PdfBytes));
        if (!string.Equals(actualHash, pdf.PdfSha256, StringComparison.OrdinalIgnoreCase))
        {
            _logger?.LogWarning("Finalized PDF hash mismatch for a stored record.");
            errorMessage = "This PDF's stored data looks inconsistent. Contact support.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    /// <summary>Default <see cref="IPdfSaveFilePicker"/> when none is supplied — only reachable if the composition root failed to register the real one; every production path registers <see cref="Services.AvaloniaPdfSaveFilePicker"/>.</summary>
    private sealed class UnavailablePdfSaveFilePicker : IPdfSaveFilePicker
    {
        public Task<PdfSaveResult> SaveAsync(byte[] pdfBytes, string suggestedFileName, CancellationToken cancellationToken = default) =>
            Task.FromResult(PdfSaveResult.Failed("PDF export is not available."));
    }

    /// <summary>Default <see cref="IFinalizedPdfLauncher"/> when none is supplied — only reachable if the composition root failed to register the real one; every production path registers <see cref="Services.TempFileFinalizedPdfLauncher"/>.</summary>
    private sealed class UnavailableFinalizedPdfLauncher : IFinalizedPdfLauncher
    {
        public Task<PdfOpenResult> OpenAsync(byte[] pdfBytes, string suggestedFileName, CancellationToken cancellationToken = default) =>
            Task.FromResult(PdfOpenResult.Failed("Opening PDFs is not available."));
    }
}

/// <summary>What the History list is narrowed to because of finalized versions of other computers.</summary>
public enum HistoryVersionFilter
{
    None,

    /// <summary>Every date with another version, whatever its state, and every date that waits for its first record.</summary>
    All,

    ToReview,
}

/// <summary>Phase 35F: one choice in the History Year filter — "All years" (<see cref="Year"/> null) or a single year.</summary>
public sealed record HistoryYearOption(int? Year, string Label)
{
    public static HistoryYearOption AllYears { get; } = new(null, "All years");

    public static HistoryYearOption For(int year) => new(year, year.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public override string ToString() => Label;
}
