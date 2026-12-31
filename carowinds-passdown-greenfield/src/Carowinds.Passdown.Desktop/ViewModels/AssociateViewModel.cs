using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Changes;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Preferences;
using Carowinds.Passdown.Application.Refresh;
using Carowinds.Passdown.Application.ProductDetails;
using Carowinds.Passdown.Application.PassPerks;
using Carowinds.Passdown.Application.PdfOutput;
using Carowinds.Passdown.Application.Seasons;
using Carowinds.Passdown.Application.Shows;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Application.Weather;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Documents.Shows;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Ert;
using Carowinds.Passdown.Domain.Hours;
using Carowinds.Passdown.Infrastructure.Preferences;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>Which hours the Passdown uses: the choice on the Overview.</summary>
public enum PassdownHoursSource
{
    Official,
    Manual,
    PrivateBuyout,
}

/// <summary>
/// Associate Passdown's internal section rail (spec Parts 2/3 — Overview / Products / Notes; Phase
/// 10C Part F). View-model-owned so a caller like <see cref="MainViewModel"/> can request a specific
/// section (e.g. a Dashboard "Open Notes" deep link) without manipulating <c>ToggleButton</c> state or
/// searching the visual tree.
/// </summary>
public enum AssociateSection
{
    Overview,
    Products,
    Notes,

    /// <summary>Phase 31E: the selected date's official shows and which of them print (rail order: Overview, Products, Shows, Notes).</summary>
    Shows,
}

/// <summary>
/// Phase 4B–4D's Associate Passdown screen state. Depends only on <see cref="IAssociatePassdownService"/>
/// (application-layer) and <see cref="IClock"/> (application-layer) — it never queries a
/// repository, calls HTTP/Playwright, or recomputes effective-hours arithmetic (every effective-hours
/// value comes from re-running the canonical <see cref="ParkHoursCalculator.Calculate"/> against the
/// composed workspace's official inputs, never a reimplementation of the -30/-45 minute rule); every
/// other value it exposes is either passed straight through from <see cref="AssociateWorkspace"/> or
/// formatted by the pure <c>Presentation</c> builders (see <see cref="ParkHoursPresentation"/> and
/// friends).
///
/// Phase 4C adds editable draft fields plus debounced autosave (spec §8.3): every bindable field
/// below mirrors one part of <see cref="AssociateDraftPayload"/>, populated from a loaded
/// <see cref="AssociateWorkspace"/> by <see cref="ApplyWorkspaceToFields"/> and converted back by
/// <see cref="BuildDraft"/> — the Application layer's <see cref="IAssociatePassdownService.SaveDraftAsync"/>
/// remains the only place a draft is actually persisted.
///
/// Phase 4D extends the same load/edit/autosave pipeline to products: <see cref="ProductSections"/>
/// and <see cref="CustomProducts"/> are populated by <see cref="BuildProductSections"/> (part of
/// <see cref="ApplyWorkspaceToFields"/>) and read back by <see cref="BuildDraft"/> exactly like every
/// scalar field — there is no second save queue or product-specific persistence path.
/// </summary>
public partial class AssociateViewModel : ViewModelBase
{
    private static readonly TimeSpan DefaultAutosaveDebounce = TimeSpan.FromMilliseconds(800);

    /// <summary>Fallback for <see cref="AssociateWorkspace.SelectedOperationalNoteSourceStates"/> when it is <see langword="null"/> (Phase 11E Part N: pre-11E workspace construction sites) — every selection reads as <see cref="OperationalNoteSourceComparisonState.Unchanged"/> rather than the ViewModel special-casing null.</summary>
    private static readonly IReadOnlyDictionary<Guid, OperationalNoteSourceComparisonState> EmptySourceStates = new Dictionary<Guid, OperationalNoteSourceComparisonState>();

    private readonly IAssociatePassdownService _service;

    private readonly IClock _clock;
    private readonly IAssociatePassdownPdfExportService _pdfExportService;
    private readonly IPdfSaveFilePicker _pdfSavePicker;
    private readonly IAssociatePassdownTemplatePreferenceStore _templatePreferenceStore;
    private readonly IClipboardService _clipboardService;
    private readonly IOfficialDataRefreshCoordinator? _refreshCoordinator;
    private readonly IUiDispatcher _uiDispatcher;

    /// <summary>Phase 37F: read only for its current cached snapshot when a PDF is captured; never refreshed or subscribed to here.</summary>
    private readonly IWeatherMonitor? _weatherMonitor;

    /// <summary>Phase 26: opens a validated official source page in the default browser (null in tests that do not supply one — no link is offered).</summary>
    private readonly IExternalLinkLauncher? _externalLinkLauncher;
    private readonly IOfficialDealsService? _dealsService;
    private readonly IProductImportantDetailsService? _importantDetailsService;
    private ProductImportantDetailsIndex _importantDetailsIndex = ProductImportantDetailsIndex.Empty;
    private int _dealsLoadGeneration;
    private readonly ILogger<AssociateViewModel>? _logger;
    private readonly TimeSpan _autosaveDebounce;
    private readonly Func<TimeSpan, CancellationToken, Task> _autosaveDelay;
    private readonly SemaphoreSlim _saveSemaphore = new(1, 1);

    private int _loadVersion;
    private Task _pendingLoad = Task.CompletedTask;
    private Task _pendingAutosave = Task.CompletedTask;
    private Task _pendingTemplatePreferenceLoad = Task.CompletedTask;
    private Task _pendingTemplatePreferenceSave = Task.CompletedTask;
    private bool _isLoadingTemplatePreference;
    private readonly PassdownWeatherOutlookSettingsViewModel _weatherOutlookPreference;
    private bool _isLoadingWeatherOutlookPreference;
    private bool _isRegroupingCountText;
    private CancellationTokenSource? _debounceCts;

    // Phase 19A: the quiet automatic check of the selected date (cancelled/superseded whenever the date
    // changes or Check Online starts), and a newer-official-data reload deferred until the editor is clean.
    private CancellationTokenSource? _autoCheckCts;
    private Task _pendingAutoCheck = Task.CompletedTask;
    private Task _pendingOfficialDataReload = Task.CompletedTask;
    private bool _officialDataReloadDeferred;

    /// <summary>The operating date the current editable fields belong to — distinct from <see cref="SelectedDate"/>, which may already hold a newer date while a flush-then-load is still switching over (Part H).</summary>
    private DateOnly? _draftDateInEdit;

    private bool _isApplyingWorkspace;
    private bool _isDirty;
    private bool _saveInFlight;

    /// <summary>Counts every edit and every workspace put on screen, so an operation that read or composed a workspace earlier can tell that it is out of date (docs/passdown-text-loss-fix.md).</summary>
    private int _editorVersion;

    internal int EditorVersion => _editorVersion;

    /// <summary>True while an edit of the open Passdown is not confirmed saved.</summary>
    internal bool HasUnsavedEdits => _isDirty || _saveInFlight;

    /// <summary>The entries on screen that are marked as not a valid time or number, as typed: they are in no draft. Null when there are none.</summary>
    internal string? RejectedText => RejectedEntries() is { Count: > 0 } entries ? string.Join('\n', entries.Select(entry => $"{entry.Name}: {entry.Text}")) : null;

    private List<(string Name, string Text, Action Reset)> RejectedEntries()
    {
        var entries = new List<(string Name, string Text, Action Reset)>();
        Add("Manual opening time", ManualHoursOverrideEnabled && _manualOpeningTimeParseError is not null, ManualOpeningTimeText, () => ManualOpeningTimeText = FormatTimeOrNull(_manualOpeningTime));
        Add("Manual closing time", ManualHoursOverrideEnabled && _manualClosingTimeParseError is not null, ManualClosingTimeText, () => ManualClosingTimeText = FormatTimeOrNull(_manualClosingTime));
        Add("Private buyout opening time", PrivateBuyoutEnabled && _privateBuyoutOpeningTimeParseError is not null, PrivateBuyoutOpeningTimeText, () => PrivateBuyoutOpeningTimeText = FormatTimeOrNull(_privateBuyoutOpeningTime));
        Add("Private buyout closing time", PrivateBuyoutEnabled && _privateBuyoutClosingTimeParseError is not null, PrivateBuyoutClosingTimeText, () => PrivateBuyoutClosingTimeText = FormatTimeOrNull(_privateBuyoutClosingTime));
        Add("North Gate time", _northGateOverrideParseError is not null, NorthGateOverrideText, () => NorthGateOverrideText = FormatTimeOrNull(_northGateOverride));
        Add("Avenue time", _avenueOverrideParseError is not null, AvenueOverrideText, () => AvenueOverrideText = FormatTimeOrNull(_avenueOverride));
        Add("Projected attendance", ProjectedAttendanceError is not null, ProjectedAttendanceText, () => ProjectedAttendanceText = FormatCountForEditor(_projectedAttendance));
        Add("Pre-solds", PreSoldsError is not null, PreSoldsText, () => PreSoldsText = FormatCountForEditor(_preSolds));
        return entries;

        void Add(string name, bool isRejected, string? text, Action reset)
        {
            if (isRejected && !string.IsNullOrEmpty(text))
            {
                entries.Add((name, text, reset));
            }
        }
    }

    // ------------------------------------------------------------------ RC.19 Stage 2: text that isn't saved (docs/rc19-stage2-unsaved-text.md)

    private UnsavedQuestionViewModel? _question;

    /// <summary>Asks before typed text is given up; set by the shell for this page and its editors.</summary>
    internal UnsavedQuestionViewModel? Question
    {
        get => _question;
        set => _question = PriceEditor.Question = EarlyRideTimeEditor.Question = value;
    }

    /// <summary>The user goes on with this rejected entry after the question: the view puts the focus there.</summary>
    internal event EventHandler<string>? RejectedEntryContinued;

    private UnsavedEditor RejectedEntriesEditor => RejectedEditor(_ => true);

    private UnsavedEditor RejectedEditor(Func<string, bool> isLeft) => new(
        () => RejectedEntries().Where(entry => isLeft(entry.Name)).ToList() switch
        {
            [] => null,
            [var only] => new UnsavedEntry(only.Name, only.Text, RejectedEntryProblem),
            var several => new UnsavedEntry("Entries that aren't valid", string.Join('\n', several.Select(entry => $"{entry.Name} {entry.Text}")), RejectedEntryProblem),
        },
        () => Task.FromResult(false),
        () => ResetRejectedEntries(isLeft),
        Continue: _ =>
        {
            SelectedSection = AssociateSection.Overview;
            Preview.ShowEditor();
            if (RejectedEntries().FirstOrDefault(entry => isLeft(entry.Name)) is { Text: not null } first)
            {
                RejectedEntryContinued?.Invoke(this, first.Text);
            }
        });

    private const string RejectedEntryProblem = "It isn't a valid time or number, so it isn't saved. Correct it, or leave without it.";

    /// <summary>Shows the last valid value again. That one is saved already, so this is not an edit.</summary>
    private void ResetRejectedEntries(Func<string, bool> isLeft)
    {
        var wasApplying = _isApplyingWorkspace;
        _isApplyingWorkspace = true;
        try
        {
            foreach (var entry in RejectedEntries().Where(entry => isLeft(entry.Name)))
            {
                entry.Reset();
            }
        }
        finally
        {
            _isApplyingWorkspace = wasApplying;
        }
    }

    /// <summary>
    /// What would be lost, or left behind unsaved, when this page or its date is left. An Early Ride Time that a sync conflict refused stays in its panel while
    /// the conflict is decided in Settings (<paramref name="forDecision"/>); entries that aren't valid stay in their fields then too.
    /// </summary>
    internal UnsavedEditor[] EditorsToLeave(bool forDecision = false) => forDecision && EarlyRideTimeEditor.HoldsRefusedText
        ? [PriceEditor.Unsaved]
        : [PriceEditor.Unsaved, EarlyRideTimeEditor.Unsaved, RejectedEntriesEditor];

    // ------------------------------------------------------------------ RC.19 Stage 3: which hours apply (docs/rc19-stage3-passdown.md)

    /// <summary>The one choice shown for park hours. A private buyout wins over manual hours, as in <see cref="ParkHoursCalculator"/>.</summary>
    public PassdownHoursSource HoursSource => PrivateBuyoutEnabled ? PassdownHoursSource.PrivateBuyout
        : ManualHoursOverrideEnabled ? PassdownHoursSource.Manual
        : PassdownHoursSource.Official;

    public bool UsesOfficialHours => HoursSource == PassdownHoursSource.Official;

    public bool UsesManualHours => HoursSource == PassdownHoursSource.Manual;

    public bool UsesPrivateBuyoutHours => HoursSource == PassdownHoursSource.PrivateBuyout;

    /// <summary>The badge only says something when the hours are not simply the official ones.</summary>
    public bool ShowsHoursBadge => ParkHours?.BadgeKind is ParkHoursBadgeKind.ManualOverride or ParkHoursBadgeKind.PrivateBuyout;

    /// <summary>The official hours beside others that are in use, so the difference stays visible.</summary>
    public string? OfficialHoursNote => !UsesOfficialHours && Workspace is { } workspace
        ? $"Official: {ParkHoursPresentation.Build(RecomputeParkHours(workspace.ParkHours, false, null, null, false, null, null, null, null)).HeadlineText}"
        : null;

    /// <summary>"Normally 9:30 AM" beside a changed gate time.</summary>
    public string? NorthGateNormalText => NorthGateIsOverridden ? NormalGateText(hours => hours.NorthGateText) : null;

    public string? AvenueNormalText => AvenueIsOverridden ? NormalGateText(hours => hours.AvenueText) : null;

    private string? NormalGateText(Func<ParkHoursPresentation, string?> gate) => Workspace is { } workspace
        && gate(ParkHoursPresentation.Build(RecomputeParkHours(
            workspace.ParkHours,
            ManualHoursOverrideEnabled, _manualOpeningTime, _manualClosingTime,
            PrivateBuyoutEnabled, _privateBuyoutOpeningTime, _privateBuyoutClosingTime,
            null, null))) is { } time
        ? $"Normally {time}"
        : null;

    /// <summary>
    /// Changes which hours apply. The times typed for the others are kept, as before; an entry there that isn't valid would disappear with its
    /// field, so it is asked about first.
    /// </summary>
    [RelayCommand]
    private Task UseHoursAsync(PassdownHoursSource source)
    {
        if (source == HoursSource)
        {
            return Task.CompletedTask;
        }

        void Apply()
        {
            ManualHoursOverrideEnabled = source == PassdownHoursSource.Manual;
            PrivateBuyoutEnabled = source == PassdownHoursSource.PrivateBuyout;
        }

        if (Question is null)
        {
            Apply();
            return Task.CompletedTask;
        }

        return Question.LeaveAsync(Apply, RejectedEditor(name =>
            (source != PassdownHoursSource.Manual && name.StartsWith("Manual ", StringComparison.Ordinal))
            || (source != PassdownHoursSource.PrivateBuyout && name.StartsWith("Private buyout ", StringComparison.Ordinal))));
    }

    /// <summary>The hours and gate texts above all follow from <see cref="ParkHours"/>, so they are announced with it.</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(ParkHours))
        {
            foreach (var name in HoursTexts)
            {
                base.OnPropertyChanged(new PropertyChangedEventArgs(name));
            }
        }
    }

    private static readonly string[] HoursTexts =
    [
        nameof(HoursSource), nameof(UsesOfficialHours), nameof(UsesManualHours), nameof(UsesPrivateBuyoutHours),
        nameof(ShowsHoursBadge), nameof(OfficialHoursNote), nameof(NorthGateNormalText), nameof(AvenueNormalText),
    ];

    /// <summary>"Compare and choose" beside the message about a sync conflict: opens the review that is already there.</summary>
    public event EventHandler? ReviewConflictsRequested;

    [RelayCommand]
    private void ReviewConflicts() => ReviewConflictsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Every way the user changes the date: asks first when that would lose what was typed. The setter itself never asks.</summary>
    internal Task GoToDateAsync(DateOnly date)
    {
        if (Question is null || date == SelectedDate)
        {
            SelectedDate = date;
            return Task.CompletedTask;
        }

        return Question.LeaveAsync(() => SelectedDate = date, EditorsToLeave());
    }

    /// <summary>Text in an editor that a reload would close or empty: newer data waits until it is saved or given up.</summary>
    private bool HoldsEditorText => EarlyRideTimeEditor.IsDirty || PriceEditor.IsDirty;

    /// <summary>Something typed for <paramref name="shown"/>, while another date was being read, that its workspace would replace.</summary>
    private bool WouldLoseText(DateOnly shown) =>
        Question is not null && (PriceEditor.IsDirty || RejectedText is not null || (EarlyRideTimeEditor.IsDirty && EarlyRideTimeEditor.TargetDate == shown));

    // The latest Early Ride Time refresh: an older one finishing later never shows its older value.
    private int _ertRefreshVersion;

    // Phase 23A: set while a blocked date switch puts SelectedDate back on the date still in edit, so
    // that restore is not itself treated as a new date change (no flush, no load).
    private bool _isRestoringSelectedDate;

    /// <summary>
    /// Phase 23A: the most save passes one flush makes. A pass only repeats when the associate kept
    /// typing while the previous pass was writing; a failed pass always ends the flush immediately, so
    /// a persistent storage failure costs exactly one attempt per flush — never a retry loop.
    /// </summary>
    internal const int MaxFlushSavePasses = 3;

    internal const string DateSwitchBlockedMessage =
        "Your changes could not be saved on this computer, so the date was not changed. Select Retry Save, then try again.";

    internal const string DateSwitchBlockedByErtMessage =
        "Your Early Ride Time changes are not saved yet, so the date was not changed. Save them, or select Close in the Early Ride Time panel to discard them, then try again.";

    internal const string CheckOnlineBlockedMessage =
        "Not checked online: your changes could not be saved on this computer. Select Retry Save, then check again.";

    internal const string NoteChangeBlockedMessage =
        "The note was not changed because your other changes could not be saved on this computer. Select Retry Save, then try again.";

    internal const string NoteChangeFailedMessage =
        "The note change was not saved on this computer. Please try it again.";

    internal const string EarlierNoteChangeFailedMessage =
        "An earlier note change was not saved on this computer. Please check the notes and try it again.";

    internal const string NoteChangeUnconfirmedMessage =
        "It is not certain that the note change was saved. Check the notes after your next successful save, or try the change again.";

    internal static string NoteChangeOnOtherDateMessage(DateOnly date) => string.Create(
        System.Globalization.CultureInfo.InvariantCulture, $"A note change for {date:MMMM d, yyyy} may not have been saved. Open that date to check its notes.");

    internal const string PdfBlockedMessage =
        "The PDF was not created because your changes could not be saved on this computer. Select Retry Save, then try again.";

    internal const string DateSwitchBlockedByTextMessage =
        "The date was not changed because something you typed is not saved yet. Save, correct or clear it, then change the date.";

    internal const string CloseBlockedByPriceMessage =
        "The price you typed is not saved yet. Save it, or close the app again to discard it and exit.";

    internal const string CloseBlockedByErtMessage =
        "Your Early Ride Time changes are not saved yet. Save them, or close the app again to discard them and exit.";

    internal const string CloseBlockedByRejectedEntryMessage =
        "An entry marked in this Passdown is not a valid time or number, so it is not saved. Correct it, or close the app again to discard it and exit.";

    internal const string CloseBlockedMessage =
        "Your latest changes could not be saved on this computer. Select Retry Save, or close the app again to discard them and exit.";

    // Phase 18B REL-004: the content hash of each persisted record this editor last loaded or saved —
    // the expected base of its next save, so a version Personal Sync changed underneath the editor is
    // never silently overwritten (see IAssociatePassdownService.SaveEditorDraftAsync).
    private string? _draftBaseHash;
    // A failed note change whose result could not be read yet. The editor must not save this date before it is settled.
    private UnsettledNoteChange? _unsettledNoteChange;

    // SyncConflictMessage says that a save was refused; the next successful save withdraws it.
    private bool _conflictBlocksSaving;

    // The date and note NoteChangeMessage is about: a change that succeeded withdraws only the message about itself.
    private (DateOnly Date, Guid NoteId)? _noteChangeMessageSubject;
    // Phase 36C: the Early Ride Time editor's own hashes and baseline live in EarlyRideTimeEditorViewModel.

    internal const string DraftSyncConflictMessage =
        "This date was changed on another device while you were editing. Your edits are saved on this computer and the other version is kept too — choose which to keep under Personal Sync conflicts.";

    private int? _projectedAttendance;
    private int? _preSolds;

    /// <summary>
    /// The last successfully parsed (or loaded) Manual Hours / Private Buyout time, kept separate
    /// from the editable <c>*Text</c> properties so an invalid/unparseable keystroke can never
    /// overwrite it (Phase 13E Part N/AH #9-10) — mirrors <see cref="ProductRowViewModel"/>'s
    /// "last valid override" pattern. <c>*TimeParseError</c> holds the current parser message, if any;
    /// <see cref="ManualOpeningTimeError"/> and friends combine it with the "required while enabled"
    /// rule (Part R).
    /// </summary>
    private TimeOnly? _manualOpeningTime;
    private TimeOnly? _manualClosingTime;
    private TimeOnly? _privateBuyoutOpeningTime;
    private TimeOnly? _privateBuyoutClosingTime;
    private string? _manualOpeningTimeParseError;
    private string? _manualClosingTimeParseError;
    private string? _privateBuyoutOpeningTimeParseError;
    private string? _privateBuyoutClosingTimeParseError;

    /// <summary>
    /// Phase 18D: the last valid committed North Gate/Avenue override for the selected date (null =
    /// use the calculated default), kept apart from the editable <c>*Text</c> exactly like the
    /// Manual Hours fields above so a malformed entry can never become draft data.
    /// </summary>
    private TimeOnly? _northGateOverride;
    private TimeOnly? _avenueOverride;
    private string? _northGateOverrideParseError;
    private string? _avenueOverrideParseError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWorkspace))]
    [NotifyPropertyChangedFor(nameof(ParkHours))]
    [NotifyPropertyChangedFor(nameof(EarlyRideTimeStatusText))]
    [NotifyPropertyChangedFor(nameof(EarlyRideTimeIsOverride))]
    [NotifyPropertyChangedFor(nameof(EarlyRideTimeIsConfigured))]
    [NotifyPropertyChangedFor(nameof(EarlyRideTimeIsNotConfigured))]
    [NotifyPropertyChangedFor(nameof(EarlyRideTimeIsNoErt))]
    [NotifyPropertyChangedFor(nameof(SaveStatus))]
    [NotifyPropertyChangedFor(nameof(SaveStatusText))]
    [NotifyCanExecuteChangedFor(nameof(CreatePdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyForTeamsCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenMorningMessageCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenGuestShowsCommand))]
    public partial AssociateWorkspace? Workspace { get; set; }

    /// <summary>
    /// Editable, data-driven per-category product sections (spec Phase 4D Part B). Rebuilt only by
    /// <see cref="BuildProductSections"/> — a load, date switch, or Check Online — never derived as a
    /// live getter off <see cref="Workspace"/>, so a mid-edit reassignment of <see cref="Workspace"/>
    /// (e.g. <see cref="SaveDraftNowAsync"/> after an autosave) never resets an in-progress edit or
    /// steals focus from a control the associate is actively using.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProductSections))]
    public partial IReadOnlyList<ProductCategorySectionViewModel> ProductSections { get; set; } = [];

    /// <summary>Manager-added custom/internal products (spec Phase 4D Part F), independent of <see cref="ProductSections"/> — a custom entry has no official source category.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomProducts))]
    public partial ObservableCollection<CustomProductRowViewModel> CustomProducts { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedDateForPicker))]
    [NotifyPropertyChangedFor(nameof(DateNavigation))]
    [NotifyPropertyChangedFor(nameof(IsCalendarTodayHighlighted))]
    [NotifyPropertyChangedFor(nameof(AvailableOperationalNoteSuggestionsHeading))]
    [NotifyPropertyChangedFor(nameof(SelectedMonthLabel))]
    [NotifyPropertyChangedFor(nameof(EarlyRideTimeStatusText))]
    public partial DateOnly SelectedDate { get; set; }

    /// <summary>
    /// Which of Overview/Products/Shows/Notes is currently shown (Phase 10C Part F) — deliberately
    /// independent of <see cref="SelectedDate"/>: switching this never loads, saves, or otherwise
    /// touches draft data, exactly like the view-layer <c>ToggleButton</c> state it replaces.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverviewSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsProductsSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsNotesSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsShowsSectionSelected))]
    public partial AssociateSection SelectedSection { get; set; } = AssociateSection.Overview;

    public bool IsOverviewSectionSelected => SelectedSection == AssociateSection.Overview;

    public bool IsProductsSectionSelected => SelectedSection == AssociateSection.Products;

    public bool IsNotesSectionSelected => SelectedSection == AssociateSection.Notes;

    public bool IsShowsSectionSelected => SelectedSection == AssociateSection.Shows;

    // Phase 35C: leaving Products closes an open price editor without saving.
    partial void OnSelectedSectionChanged(AssociateSection value) => PriceEditor?.CancelIfOpen();

    // ------------------------------------------------------------------ Phase 35C: Products price popover, collapse, search

    /// <summary>
    /// Phase 35C: the one anchored "Edit display price" popover (docs/phase35c-products-pricing-redesign.md). It
    /// targets a row instance and the date in edit; a date switch, section switch or list rebuild closes it unsaved,
    /// and Save re-checks both so a stale editor can never write to another product or date.
    /// </summary>
    public PriceEditorViewModel PriceEditor { get; }

    /// <summary>Category names the associate collapsed this session (view state only — never printed or saved).</summary>
    private readonly HashSet<string> _collapsedProductSections = new(StringComparer.Ordinal);

    /// <summary>Phase 35C: filters product and custom rows by visible words. View state only; never saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoProductSearchMatches))]
    public partial string? ProductSearchText { get; set; }

    /// <summary>Phase 35C: a search is active and matches no product or custom row.</summary>
    public bool HasNoProductSearchMatches => !string.IsNullOrWhiteSpace(ProductSearchText)
        && !ProductSections.Any(section => section.IsSectionVisible)
        && !CustomProducts.Any(row => row.IsSearchMatch);

    partial void OnProductSearchTextChanged(string? value)
    {
        PriceEditor?.RequestClose();
        ApplyProductSearch();
    }

    private void ApplyProductSearch()
    {
        foreach (var section in ProductSections)
        {
            section.ApplySearch(ProductSearchText);
        }

        var active = !string.IsNullOrWhiteSpace(ProductSearchText);
        foreach (var row in CustomProducts)
        {
            row.IsSearchMatch = !active || row.MatchesSearch(ProductSearchText!);
        }

        OnPropertyChanged(nameof(HasNoProductSearchMatches));
        OnPropertyChanged(nameof(CustomProductsSummaryText));
    }

    /// <summary>Phase 35C: "2 items · 1 included" for the Custom &amp; Internal Items heading.</summary>
    public string CustomProductsSummaryText
    {
        get
        {
            var visible = CustomProducts.Where(row => row.IsSearchMatch).ToList();
            return visible.Count == 0 && CustomProducts.Count == 0
                ? "No items"
                : $"{visible.Count} {(visible.Count == 1 ? "item" : "items")} · {visible.Count(row => row.IncludeOnPdf)} included";
        }
    }

    private void OpenPriceEditor(IPriceEditTarget target)
    {
        var date = _draftDateInEdit ?? SelectedDate;
        if (!IsPriceEditTargetCurrent(target, date))
        {
            return;
        }

        if (Question is null)
        {
            PriceEditor.Open(target, date);
        }
        else
        {
            _ = Question.LeaveAsync(() => PriceEditor.Open(target, date), PriceEditor.Unsaved);
        }
    }

    /// <summary>
    /// Phase 35C: the editor's target is still a row on screen for the date it was opened on, and that date is still
    /// both the selected date and the date in edit (no switch is in progress).
    /// </summary>
    private bool IsPriceEditTargetCurrent(IPriceEditTarget target, DateOnly date) =>
        SelectedDate == date
        && (_draftDateInEdit ?? SelectedDate) == date
        && target switch
        {
            ProductRowViewModel row => ProductSections.Any(section => section.Products.Contains(row)),
            CustomProductRowViewModel custom => CustomProducts.Contains(custom),
            _ => false,
        };

    private void OnProductSectionExpandedChanged(ProductCategorySectionViewModel section)
    {
        if (section.IsExpanded)
        {
            _collapsedProductSections.Remove(section.CategoryDisplayName);
        }
        else
        {
            _collapsedProductSections.Add(section.CategoryDisplayName);
            if (PriceEditor.Target is ProductRowViewModel row && section.Products.Contains(row))
            {
                PriceEditor.RequestClose(); // its anchor is about to disappear.
            }
        }
    }

    partial void OnProductSectionsChanged(IReadOnlyList<ProductCategorySectionViewModel> value)
    {
        PriceEditor?.CloseForRebuiltRows();
        OnPropertyChanged(nameof(HasNoProductSearchMatches));
    }

    partial void OnCustomProductsChanged(ObservableCollection<CustomProductRowViewModel> oldValue, ObservableCollection<CustomProductRowViewModel> newValue)
    {
        if (PriceEditor?.Target is CustomProductRowViewModel)
        {
            PriceEditor.CloseForRebuiltRows();
        }

        if (oldValue is not null)
        {
            oldValue.CollectionChanged -= OnCustomProductsCollectionChanged;
            foreach (var row in oldValue)
            {
                row.PropertyChanged -= OnCustomProductRowPropertyChanged;
            }
        }

        newValue.CollectionChanged += OnCustomProductsCollectionChanged;
        foreach (var row in newValue)
        {
            row.PropertyChanged += OnCustomProductRowPropertyChanged;
        }

        OnPropertyChanged(nameof(CustomProductsSummaryText));
    }

    private void OnCustomProductsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        foreach (var row in e.NewItems?.OfType<CustomProductRowViewModel>() ?? [])
        {
            row.PropertyChanged += OnCustomProductRowPropertyChanged;
            row.IsSearchMatch = string.IsNullOrWhiteSpace(ProductSearchText) || row.MatchesSearch(ProductSearchText);
        }

        foreach (var row in e.OldItems?.OfType<CustomProductRowViewModel>() ?? [])
        {
            row.PropertyChanged -= OnCustomProductRowPropertyChanged;
            PriceEditor.CancelIfTarget(row);
        }

        OnPropertyChanged(nameof(CustomProductsSummaryText));
        OnPropertyChanged(nameof(HasNoProductSearchMatches));
    }

    private void OnCustomProductRowPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CustomProductRowViewModel.IncludeOnPdf))
        {
            OnPropertyChanged(nameof(CustomProductsSummaryText));
        }
    }

    [RelayCommand]
    private void ShowOverviewSection() => ShowSection(AssociateSection.Overview);

    [RelayCommand]
    private void ShowProductsSection() => ShowSection(AssociateSection.Products);

    [RelayCommand]
    private void ShowNotesSection() => ShowSection(AssociateSection.Notes);

    [RelayCommand]
    private void ShowShowsSection() => ShowSection(AssociateSection.Shows);

    /// <summary>Only a typed price goes with its section; everything else keeps its text on this page.</summary>
    private void ShowSection(AssociateSection section)
    {
        if (Question is null || section == SelectedSection)
        {
            SelectedSection = section;
        }
        else
        {
            _ = Question.LeaveAsync(() => SelectedSection = section, PriceEditor.Unsaved);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(CheckOnlineCommand))]
    [NotifyCanExecuteChangedFor(nameof(CreatePdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyForTeamsCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenMorningMessageCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenGuestShowsCommand))]
    public partial bool IsLoadingDate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(CheckOnlineCommand))]
    [NotifyCanExecuteChangedFor(nameof(CreatePdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyForTeamsCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenMorningMessageCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenGuestShowsCommand))]
    public partial bool IsCheckingOnline { get; set; }

    /// <summary>
    /// Phase 19A: true while the quiet automatic check of the selected (today/future, missing/stale)
    /// date is actually online. Deliberately separate from <see cref="IsCheckingOnline"/>: it never
    /// disables Check Online, Create PDF, or Copy, and never blocks the screen.
    /// </summary>
    [ObservableProperty]
    public partial bool IsAutoCheckingDate { get; set; }

    /// <summary>Phase 19A: the shared app-wide official-data freshness line (null only in tests that do not supply one).</summary>
    public OfficialDataStatusViewModel? OfficialDataStatus { get; }

    /// <summary>Concise in-progress copy such as "Checked Fast Lane — 3 of 4 complete" (spec Part F). Null while not refreshing.</summary>
    [ObservableProperty]
    public partial string? RefreshStatusMessage { get; set; }

    /// <summary>The unobtrusive post-refresh summary, e.g. "Updated successfully." (spec Part F). Cleared at the start of the next check.</summary>
    [ObservableProperty]
    public partial string? RefreshResultMessage { get; set; }

    [ObservableProperty]
    public partial bool RefreshHadFailures { get; set; }

    /// <summary>Set when a local date load itself fails unexpectedly (e.g. a corrupt local database) — distinct from a normal, expected "Check Online" failure, which is reported via <see cref="RefreshResultMessage"/> instead.</summary>
    [ObservableProperty]
    public partial string? LoadErrorMessage { get; set; }

    /// <summary>
    /// Phase 18B REL-004: set when a save from this screen found that Personal Sync had changed the
    /// same record while it was open. Nothing was overwritten or lost: this device's edits were saved
    /// and the other device's version is preserved as a Personal Sync conflict awaiting an explicit
    /// choice. Cleared when another date is loaded.
    /// </summary>
    [ObservableProperty]
    public partial string? SyncConflictMessage { get; set; }

    /// <summary>Presentation-only save lifecycle (spec §8.3's "unsaved -> saving -> saved"); see <see cref="AssociateAutosaveState"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveStatusText))]
    [NotifyPropertyChangedFor(nameof(SaveStatusDetailText))]
    [NotifyPropertyChangedFor(nameof(IsSaveFailed))]
    [NotifyCanExecuteChangedFor(nameof(RetrySaveCommand))]
    public partial AssociateAutosaveState AutosaveState { get; set; } = AssociateAutosaveState.Saved;

    /// <summary>Phase 23A: true while the most recent save attempt failed — shows the Retry Save action.</summary>
    public bool IsSaveFailed => AutosaveState == AssociateAutosaveState.SaveFailed;

    /// <summary>
    /// Phase 23A: what was held back because the unsaved edits could not be written (a date switch,
    /// Check Online, a note change, a PDF, or closing the app). Null when nothing is blocked; cleared by
    /// the next successful save or date load.
    /// </summary>
    [ObservableProperty]
    public partial string? SaveBlockedMessage { get; set; }

    /// <summary>
    /// Why the last note change did not take effect, or null. Unlike <see cref="SaveBlockedMessage"/> a successful save of something else
    /// does not clear it: only the next note change or another date does.
    /// </summary>
    [ObservableProperty]
    public partial string? NoteChangeMessage { get; set; }

    /// <summary>
    /// Phase 23: the reason the most recent save attempt failed (the exception message), or null once a
    /// save succeeds or another date is loaded. Kept so the failure is explained, not only flagged.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveStatusDetailText))]
    public partial string? SaveFailureReason { get; set; }

    /// <summary>Tooltip / Narrator help text for the save chip: the failure reason after a failed save, otherwise null.</summary>
    public string? SaveStatusDetailText => AutosaveState == AssociateAutosaveState.SaveFailed
        ? $"The last save on this computer failed: {SaveFailureReason ?? "unknown error"} Your edits are still on screen; select Retry Save or make another change to try again."
        : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ParkHours))]
    [NotifyPropertyChangedFor(nameof(ManualHoursWarningText))]
    [NotifyPropertyChangedFor(nameof(ManualOpeningTimeError))]
    [NotifyPropertyChangedFor(nameof(ManualClosingTimeError))]
    public partial bool ManualHoursOverrideEnabled { get; set; }

    /// <summary>
    /// Free-typed Manual Hours opening time (Phase 13E — replaces the stock <c>TimePicker</c>).
    /// Bound with <c>UpdateSourceTrigger=LostFocus</c> (see <c>AssociateView.axaml</c>) so parsing/
    /// normalization runs once per commit (Tab/Enter/click-away), never per keystroke — this is what
    /// lets <see cref="OnManualOpeningTimeTextChanged"/> safely rewrite the field to its canonical
    /// display (Part P) without fighting the associate mid-type. See <see cref="OperationalTimeParser"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ManualOpeningTimeText { get; set; }

    [ObservableProperty]
    public partial string? ManualClosingTimeText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ParkHours))]
    [NotifyPropertyChangedFor(nameof(PrivateBuyoutHoursWarningText))]
    [NotifyPropertyChangedFor(nameof(PrivateBuyoutOpeningTimeError))]
    [NotifyPropertyChangedFor(nameof(PrivateBuyoutClosingTimeError))]
    public partial bool PrivateBuyoutEnabled { get; set; }

    [ObservableProperty]
    public partial string? PrivateBuyoutOpeningTimeText { get; set; }

    [ObservableProperty]
    public partial string? PrivateBuyoutClosingTimeText { get; set; }

    [ObservableProperty]
    public partial string? PrivateBuyoutDetails { get; set; }

    /// <summary>
    /// Phase 18D: free-typed North Gate override (blank = use the calculated default — the default is
    /// never copied in). Same LostFocus commit/normalize/parse path as the Manual Hours fields.
    /// </summary>
    [ObservableProperty]
    public partial string? NorthGateOverrideText { get; set; }

    /// <summary>Phase 18D: free-typed Avenue override — same contract as <see cref="NorthGateOverrideText"/>, independent of it.</summary>
    [ObservableProperty]
    public partial string? AvenueOverrideText { get; set; }

    public string? NorthGateOverrideError => _northGateOverrideParseError;

    public string? AvenueOverrideError => _avenueOverrideParseError;

    /// <summary>True while a North Gate override is in effect for the selected date — drives the subtle "Override" caption and the Reset action.</summary>
    public bool NorthGateIsOverridden => LiveParkHours?.Effective.IsNorthGateOverridden ?? false;

    public bool AvenueIsOverridden => LiveParkHours?.Effective.IsAvenueOverridden ?? false;

    /// <summary>True whenever an override is stored for the selected date — even on a Closed date where it is not applied — so Reset is always reachable.</summary>
    public bool CanResetNorthGateOverride => _northGateOverride is not null;

    public bool CanResetAvenueOverride => _avenueOverride is not null;

    /// <summary>Phase 18D "Reset to default": removes the override only (the field goes blank); the effective time falls back to whatever the current calculated default is.</summary>
    [RelayCommand]
    private void ResetNorthGateOverride() => NorthGateOverrideText = null;

    [RelayCommand]
    private void ResetAvenueOverride() => AvenueOverrideText = null;

    [ObservableProperty]
    public partial string? ProjectedAttendanceText { get; set; }

    [ObservableProperty]
    public partial string? ProjectedAttendanceError { get; set; }

    [ObservableProperty]
    public partial string? PreSoldsText { get; set; }

    [ObservableProperty]
    public partial string? PreSoldsError { get; set; }

    /// <summary>
    /// Phase 36C: the compact Early Ride Time editor panel (Phase 17D §3), a child that owns only its own panel state and
    /// saves through <see cref="IErtConfigurationService"/>. It reads <see cref="SelectedDate"/> through a callback and
    /// never owns a date or touches the draft or autosave.
    /// </summary>
    public EarlyRideTimeEditorViewModel EarlyRideTimeEditor { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OperationalNotesCount))]
    [NotifyPropertyChangedFor(nameof(HasOperationalNotesCount))]
    [NotifyPropertyChangedFor(nameof(DailyNoteLineCount))]
    [NotifyPropertyChangedFor(nameof(DailyNoteLineCountText))]
    [NotifyPropertyChangedFor(nameof(NotesSummaryText))]
    public partial string? OperationalNotesText { get; set; }

    /// <summary>
    /// Persistent Operational Notes the supervisor has explicitly selected for the date currently in
    /// edit (Phase 11D Part V), in selection order (Part AP) — built from the frozen
    /// <see cref="AssociateDraftPayload.SelectedOperationalNotes"/> copies, never from a live
    /// <see cref="OperationalNote"/> lookup. Independent of <see cref="OperationalNotesText"/> (Part
    /// AA): selecting/deselecting a persistent note never reads or writes the manual notes text.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedOperationalNotes))]
    [NotifyPropertyChangedFor(nameof(OperationalNotesCount))]
    [NotifyPropertyChangedFor(nameof(HasOperationalNotesCount))]
    [NotifyPropertyChangedFor(nameof(NotesSummaryText))]
    [NotifyPropertyChangedFor(nameof(IncludedPersistentNotesHeading))]
    public partial IReadOnlyList<AssociateSelectedOperationalNoteRowViewModel> SelectedOperationalNotes { get; set; } = [];

    /// <summary>
    /// Persistent notes relevant to the date currently in edit that are not already selected (Phase
    /// 11D Part E/U) — recomputed on every date load and after every Add/Remove (Part AL), never
    /// polled. Uses the Associate-selected date, not Dashboard's Eastern "today".
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableOperationalNoteSuggestions))]
    public partial IReadOnlyList<AssociateOperationalNoteSuggestionRowViewModel> AvailableOperationalNoteSuggestions { get; set; } = [];

    public bool HasSelectedOperationalNotes => SelectedOperationalNotes.Count > 0;

    /// <summary>
    /// The compact notes count (Phase 17D §5; Phase 22D: shown beside "Notes" on the section rail) —
    /// the selected persistent notes plus one for the manual notes entry when it carries any text,
    /// giving the associate a single at-a-glance total without a dedicated card.
    /// </summary>
    public int OperationalNotesCount => SelectedOperationalNotes.Count + (string.IsNullOrWhiteSpace(OperationalNotesText) ? 0 : 1);

    /// <summary>Phase 22D: the rail shows the count only when there is something to count (never a bare "0").</summary>
    public bool HasOperationalNotesCount => OperationalNotesCount > 0;

    public bool HasAvailableOperationalNoteSuggestions => AvailableOperationalNoteSuggestions.Count > 0;

    /// <summary>
    /// Phase 35D: how many notes the daily text prints — the same non-empty-line rule the draft and PDF use
    /// (<see cref="ParseLines"/>), so the count can never disagree with the document.
    /// </summary>
    public int DailyNoteLineCount => ParseLines(OperationalNotesText).Count;

    /// <summary>"4 notes" under the daily editor (each prints as its own note).</summary>
    public string DailyNoteLineCountText => DailyNoteLineCount == 1 ? "1 note" : $"{DailyNoteLineCount} notes";

    /// <summary>Phase 35D: "4 daily notes · 1 persistent included" — daily text kept apart from selected persistent notes, both from live state.</summary>
    public string NotesSummaryText =>
        $"{(DailyNoteLineCount == 1 ? "1 daily note" : $"{DailyNoteLineCount} daily notes")} · {SelectedOperationalNotes.Count} persistent included";

    /// <summary>Phase 35D: "Included in this Passdown (2)".</summary>
    public string IncludedPersistentNotesHeading => $"Included in this Passdown ({SelectedOperationalNotes.Count})";

    /// <summary>
    /// Phase 35D: asks the app shell to open Operational Notes ("Manage notes"). Navigation only — it never
    /// selects, resolves or edits a note, and the date, draft and selections here stay as they are.
    /// </summary>
    public event EventHandler? OpenOperationalNotesRequested;

    [RelayCommand]
    private void OpenOperationalNotes() => OpenOperationalNotesRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>"Available for Aug 26" — the Associate-selected date, not Dashboard's Eastern "today" (Phase 11D Part E/U).</summary>
    public string AvailableOperationalNoteSuggestionsHeading =>
        $"Available for {SelectedDate.ToDateTime(TimeOnly.MinValue).ToString("MMM d", PresentationCulture.UnitedStates)}";

    [ObservableProperty]
    public partial DailyFeatureTypeOption SelectedDailyFeatureTypeOption { get; set; } = DailyFeatureTypeOption.All[0];

    [ObservableProperty]
    public partial string? DailyFeatureText { get; set; }

    /// <summary>
    /// The currently selected Associate Passdown PDF template (Phase 17C §12/§15) — a local
    /// device/presentation preference, never draft data (see <see cref="AssociatePassdownTemplatePreference"/>).
    /// Loaded once at construction (<see cref="PendingTemplatePreferenceLoad"/>) and persisted on every
    /// change; switching it never touches <see cref="Workspace"/> or triggers autosave (spec §17:
    /// "changing draft data" and "changing the template" are deliberately independent).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClassicTemplateSelected))]
    [NotifyPropertyChangedFor(nameof(IsCompactTemplateSelected))]
    [NotifyPropertyChangedFor(nameof(IsModernTemplateSelected))]
    public partial AssociatePassdownTemplateOption SelectedTemplateOption { get; set; } = AssociatePassdownTemplateOption.For(AssociatePassdownTemplate.Classic);

    /// <summary>
    /// Optional-section visibility for the Passdown Builder (Phase 8A) — all default to included,
    /// mirroring <see cref="PassdownSectionSelection.AllIncluded"/>. Day of week, date, Park Hours,
    /// Attendance, Early Ride Time, and Daily Feature are mandatory and have no corresponding
    /// property here.
    /// </summary>
    [ObservableProperty]
    public partial bool IncludeDailyAdmission { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeFastLane { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludePromotions { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeSeasonPasses { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeAddOns { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeHauntedAttractions { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeOperationalNotes { get; set; } = true;

    /// <summary>
    /// Phase 21C: the optional Shows section switch (old drafts without a Shows value load off). Phase 31D:
    /// shown under Also print; a new date starts from Settings → Passdown Preferences. Independent of
    /// which shows are selected (<see cref="ShowRows"/>): turning it off keeps the selection.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsInclusionText))]
    public partial bool IncludeShows { get; set; }

    public const string ShowsNotIncludedText = "Shows is not included in the Passdown. Turn it on under Overview ▸ Also print.";

    /// <summary>
    /// Phase 42A (UX-01): what the Shows and Season Passes switches will actually print, counted from the same document
    /// model as the PDF (<see cref="PassdownInclusionSummary"/>). Refreshed with every editor change, workspace load,
    /// refresh or restore, and date change; never saved.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsInclusionText))]
    [NotifyPropertyChangedFor(nameof(ShowsInclusionIsWarning))]
    [NotifyPropertyChangedFor(nameof(ShowsPrintSummaryText))]
    [NotifyPropertyChangedFor(nameof(SeasonPassesPrintSummaryText))]
    [NotifyPropertyChangedFor(nameof(HasPassdownInclusionSummary))]
    public partial PassdownInclusionSummary PassdownInclusion { get; private set; } = PassdownInclusionSummary.Loading;

    /// <summary>Phase 31D: on the Shows page (Phase 31E) — whether the section prints. Phase 42A: says how many selected shows will print, or why none will.</summary>
    public string ShowsInclusionText => PassdownInclusion.IsLoading
        ? (IncludeShows ? string.Empty : ShowsNotIncludedText)
        : PassdownInclusion.ShowsPageText;

    /// <summary>Phase 42A: the Shows page line is a warning whenever the Shows section won't print.</summary>
    public bool ShowsInclusionIsWarning => !PassdownInclusion.IsLoading && !PassdownInclusion.ShowsWillPrint;

    /// <summary>Phase 42A: the caption under Overview ▸ Also print ▸ Shows.</summary>
    public string ShowsPrintSummaryText => PassdownInclusion.ShowsSummaryText;

    /// <summary>Phase 42A: the caption under Overview ▸ Also print ▸ Season Passes.</summary>
    public string SeasonPassesPrintSummaryText => PassdownInclusion.SeasonPassesSummaryText;

    public bool HasPassdownInclusionSummary => !PassdownInclusion.IsLoading;

    /// <summary>
    /// Phase 42A (UX-01): recomputes <see cref="PassdownInclusion"/> from exactly what the next PDF would be built from (the
    /// capture rule of <see cref="CapturePreviewRequest"/>). Pure formatting over the loaded workspace — no I/O, no save.
    /// </summary>
    private void RefreshPassdownInclusion()
    {
        if (Workspace is not { } workspace || workspace.OperatingDate != SelectedDate)
        {
            PassdownInclusion = PassdownInclusionSummary.Loading;
            return;
        }

        var effective = _draftDateInEdit == workspace.OperatingDate ? WithDraftApplied(workspace, BuildDraft()) : workspace;
        PassdownInclusion = PassdownInclusionSummary.Build(effective, _clock.UtcNow, ShowsNotIncludedText);
    }

    /// <summary>Phase 21C: the selected date's official shows (plus any selected show no longer on the schedule, explained).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShowRows))]
    [NotifyPropertyChangedFor(nameof(ShowsSelectionSummary))]
    [NotifyCanExecuteChangedFor(nameof(SelectAllShowsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearShowsCommand))]
    public partial IReadOnlyList<AssociateShowRowViewModel> ShowRows { get; set; } = [];

    public bool HasShowRows => ShowRows.Count > 0;

    /// <summary>Phase 35D: "2 of 4 shows selected" — counted from the rows on screen, never a fixed or invented number.</summary>
    public string ShowsSelectionSummary
    {
        get
        {
            var selected = ShowRows.Count(row => row.IsSelected);
            return ShowRows.Count == 1 ? $"{selected} of 1 show selected" : $"{selected} of {ShowRows.Count} shows selected";
        }
    }

    /// <summary>
    /// Phase 35D: which long show schedules are expanded, by official show id, for <see cref="_expandedShowsDate"/>
    /// only. Presentation state: kept across a rebuild of the same date (a note added, Check Online) so the list
    /// does not snap shut under the user, dropped when the date changes; never saved, never selection.
    /// </summary>
    private readonly HashSet<string> _expandedShowIds = new(StringComparer.Ordinal);

    private DateOnly? _expandedShowsDate;

    private void OnShowExpansionChanged(string showId, bool isExpanded)
    {
        if (isExpanded)
        {
            _expandedShowIds.Add(showId);
        }
        else
        {
            _expandedShowIds.Remove(showId);
        }
    }

    private void OnShowSelectionChanged()
    {
        OnPropertyChanged(nameof(ShowsSelectionSummary));
        ScheduleAutosave();
    }

    /// <summary>Phase 21C: why there are no rows ("not published", "couldn't check", …) — null when rows are listed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShowsStatusText))]
    public partial string? ShowsStatusText { get; set; }

    public bool HasShowsStatusText => ShowsStatusText is not null;

    /// <summary>Phase 21C: "Official schedule checked 10:32 AM" (plus "latest check failed" when older data is kept).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShowsFreshnessText))]
    public partial string? ShowsFreshnessText { get; set; }

    public bool HasShowsFreshnessText => ShowsFreshnessText is not null;

    /// <summary>Phase 35D: the Shows heading's second line — the operating date, then the schedule's freshness when there is one.</summary>
    [ObservableProperty]
    public partial string ShowsSubtitleText { get; set; } = string.Empty;

    /// <summary>Phase 21C: selects every show currently on the official schedule (never a show that no longer is).</summary>
    [RelayCommand(CanExecute = nameof(HasShowRows))]
    private void SelectAllShows()
    {
        foreach (var row in ShowRows.Where(row => row.Row.State is AssociateShowRowState.Current or AssociateShowRowState.TimesChanged))
        {
            row.SetSelected(true);
        }
    }

    [RelayCommand(CanExecute = nameof(HasShowRows))]
    private void ClearShows()
    {
        foreach (var row in ShowRows)
        {
            row.SetSelected(false);
        }
    }

    /// <summary>True while <see cref="CreatePdfCommand"/> is building/saving the PDF (spec Part I) — kept separate from <see cref="IsBusy"/> so a load/Check Online in progress is the only thing that disables the export action itself.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreatePdfCommand))]
    public partial bool IsExportingPdf { get; set; }

    /// <summary>Concise post-export feedback (spec Part I #8) — success or a user-facing failure message. A cancelled picker leaves this null; cancelling is normal, not an error (spec Part I "Cancellation").</summary>
    [ObservableProperty]
    public partial string? PdfExportMessage { get; set; }

    /// <summary>
    /// The real, authoritative page count of the most recently generated PDF (Phase 13D Part AA/AB) —
    /// never a preflight estimate. Defaults to 1 (no warning) until a PDF has actually been generated
    /// for the current session; only updated when generation actually produces bytes, so it is never
    /// reset to a false "no warning" state merely because <see cref="CreatePdfCommand"/> was pressed
    /// again (Part Z: repeated presses must not hide/reset the warning).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMultiPagePdfWarning))]
    [NotifyPropertyChangedFor(nameof(MultiPageWarningText))]
    public partial int PdfPageCount { get; set; } = 1;

    public bool HasMultiPagePdfWarning => PdfPageCount > 1;

    public string? MultiPageWarningText => HasMultiPagePdfWarning
        ? $"WARNING — Passdown is {PdfPageCount} pages. Reduce content before printing if possible."
        : null;

    /// <summary>Phase 18F: subtle feedback for the last Copy action ("Today's pricing copied", "No pricing selected", or a short failure message). Null when there is nothing to say.</summary>
    [ObservableProperty]
    public partial string? CopyMessage { get; set; }

    /// <summary>True when <see cref="CopyMessage"/> reports a clipboard failure (shown in the error color) rather than a confirmation.</summary>
    [ObservableProperty]
    public partial bool CopyMessageIsError { get; set; }

    public AssociateViewModel(
        IAssociatePassdownService service,
        IClock clock,
        ILogger<AssociateViewModel>? logger = null,
        TimeSpan? autosaveDebounce = null,
        Func<TimeSpan, CancellationToken, Task>? autosaveDelay = null,
        IAssociatePassdownPdfExportService? pdfExportService = null,
        IPdfSaveFilePicker? pdfSavePicker = null,
        IErtConfigurationService? ertConfigurationService = null,
        IAssociatePassdownTemplatePreferenceStore? templatePreferenceStore = null,
        ISyncLocalChangeNotifier? syncLocalChangeNotifier = null,
        IClipboardService? clipboardService = null,
        IOfficialDataRefreshCoordinator? refreshCoordinator = null,
        IDataChangeNotifier? dataChangeNotifier = null,
        OfficialDataStatusViewModel? officialDataStatus = null,
        IUiDispatcher? uiDispatcher = null,
        IExternalLinkLauncher? externalLinkLauncher = null,
        IOfficialDealsService? dealsService = null,
        IProductImportantDetailsService? importantDetailsService = null,
        IPassPerksService? passPerksService = null,
        IPdfRasterizer? pdfRasterizer = null,
        IPdfPrintService? pdfPrintService = null,
        IPdfPreviewLayoutPreferenceStore? pdfPreviewLayoutStore = null,
        IPdfPageImageFactory? pdfPageImageFactory = null,
        IPreviewWorkScheduler? previewWorkScheduler = null,
        TimeSpan? previewDebounce = null,
        Func<TimeSpan, CancellationToken, Task>? previewDelay = null,
        IWeatherMonitor? weatherMonitor = null,
        IPassdownWeatherOutlookPreferenceStore? weatherOutlookPreferenceStore = null,
        PassdownWeatherOutlookSettingsViewModel? weatherOutlookPreference = null,
        IMorningMessageStore? morningMessageStore = null,
        IFormattedClipboardWriter? formattedClipboardWriter = null,
        IPlacementStore? placementStore = null,
        IImageClipboardWriter? imageClipboardWriter = null,
        IOperationsCalendarService? calendarService = null,
        IPlacementRulesStore? placementRulesStore = null,
        IGuestShowSchedulePdfGenerator? guestShowsPdfGenerator = null,
        IPlacementRestoreRecovery? placementRestore = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(clock);

        _service = service;
        _clock = clock;
        _logger = logger;
        _autosaveDebounce = autosaveDebounce ?? DefaultAutosaveDebounce;
        _autosaveDelay = autosaveDelay ?? Task.Delay;
        _pdfExportService = pdfExportService ?? new AssociatePassdownPdfExportService(new AssociatePassdownPdfGenerator());
        _pdfSavePicker = pdfSavePicker ?? new UnavailablePdfSaveFilePicker();
        _weatherMonitor = weatherMonitor;
        // Phase 37D: the one shared Include Weather Outlook value (Settings binds the same instance). Without one (tests,
        // fixtures) a private instance over the given store keeps the Phase 37F behaviour.
        _weatherOutlookPreference = weatherOutlookPreference ?? new PassdownWeatherOutlookSettingsViewModel(weatherOutlookPreferenceStore);
        _weatherOutlookPreference.PropertyChanged += OnSharedWeatherOutlookPreferenceChanged;

        // Phase 33: the live PDF preview / Print / Save PDF. Built from the same export service as Create
        // PDF. Without a rasterizer (tests, or a renderer that failed to compose) the pane never shows and
        // nothing is generated in the background; Print and Save PDF still generate on demand.
        Preview = new PassdownPdfPreviewViewModel(
            CapturePreviewRequest,
            () => HasWorkspace && !IsBusy,
            _pdfExportService,
            pdfRasterizer,
            pdfPrintService ?? new UnsupportedPlatformPdfPrintService(),
            _pdfSavePicker,
            pdfPreviewLayoutStore ?? new InMemoryPdfPreviewLayoutPreferenceStore(),
            pdfPageImageFactory,
            previewWorkScheduler,
            previewDebounce,
            previewDelay,
            logger: logger);
        // Phase 41A: Print Shows — the guest Shows printout for the open date, on the same PDFium preview and native
        // print / save seams as the Passdown preview (its own document; the Passdown templates are untouched).
        GuestShows = new GuestShowsPrintViewModel(
            CaptureGuestShowSchedule,
            () => _clock.UtcNow,
            guestShowsPdfGenerator ?? new GuestShowSchedulePdfGenerator(),
            pdfRasterizer,
            pdfPageImageFactory,
            pdfPrintService ?? new UnsupportedPlatformPdfPrintService(),
            _pdfSavePicker,
            previewWorkScheduler,
            logger);
        _templatePreferenceStore = templatePreferenceStore ?? new FileAssociatePassdownTemplatePreferenceStore(FileAssociatePassdownTemplatePreferenceStore.DefaultPath);
        _clipboardService = clipboardService ?? new UnavailableClipboardService();
        _refreshCoordinator = refreshCoordinator;
        _uiDispatcher = uiDispatcher ?? new AvaloniaUiDispatcher();
        _externalLinkLauncher = externalLinkLauncher;
        _dealsService = dealsService;
        _importantDetailsService = importantDetailsService;
        OfficialDataStatus = officialDataStatus;
        OfficialDetails = new OfficialDetailsDialogViewModel(externalLinkLauncher);

        // Phase 40 (spec §24A.6): the Morning Message carries the open date's saved placement picture. Placement itself is
        // its own navigation section (MainViewModel.Placement); without a store (tests, fixtures) there is no picture.
        var placementHours = calendarService is null ? null : new PlacementHoursSource(calendarService);

        // Phase 39 (spec §24): the Morning Message. Without a store (tests, fixtures) it keeps its text in memory.
        MorningMessage = new MorningMessageViewModel(
            morningMessageStore ?? new InMemoryMorningMessageStore(),
            _clipboardService,
            formattedClipboardWriter,
            CaptureMorningMessageSource,
            logger,
            _autosaveDelay,
            placementStore is null ? null : date => LoadPlacementTableAsync(placementStore, placementRulesStore, placementHours, date),
            imageClipboardWriter is null ? null : new AvaloniaPlacementImageCopier(imageClipboardWriter),
            isPlacementPartlyRestored: placementRestore is null ? null : () => placementRestore.Check() != PlacementRestoreState.None,
            utcNow: () => _clock.UtcNow);
        PriceEditor = new PriceEditorViewModel(IsPriceEditTargetCurrent);

        // Phase 36C: created before the first SelectedDate assignment below, whose workspace load closes the panel.
        EarlyRideTimeEditor = new EarlyRideTimeEditorViewModel(
            ertConfigurationService ?? new UnavailableErtConfigurationService(),
            () => SelectedDate,
            RefreshWorkspaceAsync,
            message => SyncConflictMessage = message,
            logger,
            ShowWaitingOfficialData);
        PriceEditor.Closed += (_, _) =>
        {
            if (!_isApplyingWorkspace)
            {
                ShowWaitingOfficialData();
            }
        };
        CustomProducts.CollectionChanged += OnCustomProductsCollectionChanged;

        // Phase 32: the Pass Perks panel (Products) reads the cached official perks only.
        PassPerks = passPerksService is null ? null : new PassPerksPanelViewModel(passPerksService, OfficialDetails.Open, logger);

        // "Today" in the park's own wall-clock time (spec §6.5/§6.6 use the same Eastern
        // convention for "today") rather than the host machine's arbitrary local time zone.
        // Phase 37F follow-up: "Include Weather Outlook" is a device preference like the PDF style. It is loaded before
        // the first date starts loading, and PDF captures wait for it, so no document is ever built with the default
        // when another choice is saved.
        PendingWeatherOutlookPreferenceLoad = LoadWeatherOutlookPreferenceAsync();

        SelectedDate = DateOnly.FromDateTime(EasternTimeZone.ConvertFromUtc(clock.UtcNow).DateTime);

        // Phase 17C §15: loaded once here, independent of the date-load pipeline above — the
        // template preference is device/presentation state, never part of a date's workspace.
        _pendingTemplatePreferenceLoad = LoadTemplatePreferenceAsync();

        // Phase 18B REL-004: published from a background sync pass; every reaction runs on the UI thread.
        if (syncLocalChangeNotifier is not null)
        {
            syncLocalChangeNotifier.LocalDataChanged += (_, changed) =>
                _uiDispatcher.Post(() => _pendingSyncReload = HandleSyncLocalChangesAsync(changed)); // Phase 36C: the injected seam (AvaloniaUiDispatcher in the app).
        }

        // Phase 19A: newer official data (an automatic check, or a refresh started elsewhere) reloads the
        // presentation of the selected date. Personal Sync changes keep their own REL-004 path above.
        if (dataChangeNotifier is not null)
        {
            dataChangeNotifier.Changed += (_, change) =>
            {
                if (change.Kind is DataChangeKind.OfficialData or DataChangeKind.HistoricalOfficialData)
                {
                    _uiDispatcher.Post(() => _pendingOfficialDataReload = HandleOfficialDataChangedAsync(change));
                }
                else if (change.Kind is DataChangeKind.OperatingDay)
                {
                    // Phase 35D follow-up: the Eastern date rolled over while the app stayed open (published by the
                    // existing refresh scheduler — no timer of our own). Only the "is this today?" presentation
                    // changes: the selected date, draft and preview stay exactly as they are.
                    _uiDispatcher.Post(RefreshTodayIndicators);
                }
            };
        }
    }

    /// <summary>The in-flight (or most recent) automatic date check, so a test can await it.</summary>
    public Task PendingAutoCheck => _pendingAutoCheck;

    /// <summary>The in-flight (or most recent) reload triggered by newer official data, so a test can await it.</summary>
    public Task PendingOfficialDataReload => _pendingOfficialDataReload;

    /// <summary>The in-flight (or most recent) reload after Settings → Passdown Preferences changed, so a test can await it.</summary>
    public Task PendingDefaultsRefresh { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Phase 31D: Settings → Passdown Preferences changed. Only an open date with no saved draft and no
    /// unsaved edits is re-composed (so it shows the new defaults); a saved date is never touched, so its own
    /// saved selections — including explicitly unchecked ones — always win. Never an online check.
    /// </summary>
    public void RequestNewPassdownDefaultsRefresh() =>
        _uiDispatcher.Post(() => PendingDefaultsRefresh = RefreshNewPassdownDefaultsAsync());

    internal async Task RefreshNewPassdownDefaultsAsync()
    {
        try
        {
            var date = SelectedDate;
            if (!IsShowingUnsavedDefaultDraft(date))
            {
                return;
            }

            if (await LoadForCleanEditorAsync(date, () => IsShowingUnsavedDefaultDraft(date)).ConfigureAwait(true) is not { SaveStatus.State: AssociateSaveState.NeverSaved } workspace)
            {
                return; // something changed while loading (an edit, a save, a date switch): leave it alone.
            }

            var ertPanelWasOpen = EarlyRideTimeEditor.IsErtEditorOpen;
            ApplyWorkspaceToFields(workspace);
            EarlyRideTimeEditor.IsErtEditorOpen = ertPanelWasOpen;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "Failed to show the new Passdown defaults for the selected date; the previous selections are still shown.");
        }
    }

    private bool IsShowingUnsavedDefaultDraft(DateOnly date) =>
        Workspace is { } current
        && current.OperatingDate == date
        && _draftDateInEdit == date
        && current.SaveStatus.State == AssociateSaveState.NeverSaved
        && !_isDirty && !_saveInFlight && !IsCheckingOnline && !HoldsEditorText;

    /// <summary>
    /// Phase 19A: after a date's local data is shown, quietly check it online when it is today or a
    /// future date whose official data is missing or stale (the coordinator decides; past dates never
    /// go online automatically). Any earlier automatic check is superseded first, so rapid date changes
    /// never fan out into overlapping requests, and a late result can never be applied to another date
    /// — the reload it triggers is keyed to the date it checked.
    /// </summary>
    private void StartAutomaticDateCheck(DateOnly date)
    {
        CancelAutomaticDateCheck();
        if (_refreshCoordinator is null)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _autoCheckCts = cts;
        _pendingAutoCheck = RunAutomaticDateCheckAsync(date, cts);
    }

    private void CancelAutomaticDateCheck()
    {
        _autoCheckCts?.Cancel();
        _autoCheckCts = null;
        IsAutoCheckingDate = false;
    }

    private async Task RunAutomaticDateCheckAsync(DateOnly date, CancellationTokenSource cts)
    {
        try
        {
            await _refreshCoordinator!.CheckDateIfStaleAsync(
                date,
                onCheckStarted: () => _uiDispatcher.Post(() =>
                {
                    if (_autoCheckCts == cts)
                    {
                        IsAutoCheckingDate = true;
                    }
                }),
                cts.Token).ConfigureAwait(true);

            // A completed check publishes an OfficialData change for this date; HandleOfficialDataChangedAsync
            // applies it (only if this date is still selected and the editor is clean).
        }
        catch (OperationCanceledException)
        {
            // Superseded by another date, Check Online, or shutdown.
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Automatic online check failed for {OperatingDate}; cached information is still shown.", date);
        }
        finally
        {
            if (_autoCheckCts == cts)
            {
                _autoCheckCts = null;
                IsAutoCheckingDate = false;
            }

            cts.Dispose();
        }
    }

    /// <summary>
    /// Phase 19A: re-reads the selected date's local workspace after official cached data changed, so
    /// Associate, Create PDF and Copy all read the same newer prices (they all consume
    /// <see cref="Workspace"/>). Never touches the network, never autosaves (a load is applied through
    /// <see cref="ApplyWorkspaceToFields"/>, which is not a user edit), and never overwrites unsaved
    /// edits: a dirty editor defers the reload until its next successful autosave. Manual values
    /// (attendance, pre-solds, gate/hours overrides, display-price overrides) live in the draft, which an
    /// online refresh never writes, so they always survive. Internal so tests can drive it directly.
    /// </summary>
    internal async Task HandleOfficialDataChangedAsync(DataChange change)
    {
        try
        {
            var date = SelectedDate;
            if (!change.MayAffect(date) || IsCheckingOnline)
            {
                return; // Check Online applies its own result.
            }

            if (_draftDateInEdit != date)
            {
                _editorVersion++; // a load in flight may have read already: it reads again.
                return;
            }

            if (_isDirty || _saveInFlight || HoldsEditorText)
            {
                _officialDataReloadDeferred = true;
                return;
            }

            await ReloadOfficialDataAsync(date).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _officialDataReloadDeferred = true; // still waiting: tried again after the next save, Close or change.
            _logger?.LogWarning(ex, "Failed to show newer official data for the selected date; the previous information is still shown.");
        }
    }

    private async Task ReloadOfficialDataAsync(DateOnly date)
    {
        _officialDataReloadDeferred = false;
        var ertPanelWasOpen = EarlyRideTimeEditor.IsErtEditorOpen;

        if (await LoadForCleanEditorAsync(date, () => _draftDateInEdit == date && !IsCheckingOnline && !HoldsEditorText).ConfigureAwait(true) is not { } workspace)
        {
            _officialDataReloadDeferred = date == SelectedDate;
            return;
        }

        if (Workspace is { } current && current.OperatingDate == date
            && _draftBaseHash == workspace.DraftContentHash // else Personal Sync imported another version, which the fields do not show yet.
            && HasSameEditableOfficialContent(current, workspace))
        {
            // Nothing an associate edits changed (only verification timestamps): swap the workspace in
            // without rebuilding the product rows, so focus and scroll position are left alone.
            Workspace = workspace;
            return;
        }

        ApplyWorkspaceToFields(workspace);
        EarlyRideTimeEditor.IsErtEditorOpen = ertPanelWasOpen;
    }

    /// <summary>True when two workspaces for the same date show the same official products, prices and hours — differing at most in when they were verified.</summary>
    private static bool HasSameEditableOfficialContent(AssociateWorkspace current, AssociateWorkspace reloaded)
    {
        var unverified = AssociateVerificationInfo.NotCheckedYet;
        if (current.ParkHours with { Verification = unverified } != reloaded.ParkHours with { Verification = unverified }
            || current.Products.Count != reloaded.Products.Count)
        {
            return false;
        }

        return current.Products.Zip(reloaded.Products).All(pair =>
            pair.First with { Verification = unverified } == pair.Second with { Verification = unverified });
    }

    private Task _pendingSyncReload = Task.CompletedTask;

    /// <summary>
    /// Phase 18B REL-004 product rule: "auto-reload clean editors; preserve dirty editors and require
    /// explicit conflict resolution." Reloads the selected date only when it has no unsaved draft edits
    /// (and no save in flight) — re-checked after the read, since typing can happen while it is in
    /// flight. A dirty draft is left exactly as the associate has it; its next save is conditional on
    /// the version it loaded, so it becomes an explicit conflict rather than an overwrite. An open
    /// Early Ride Time panel keeps its unsaved values the same way and is only re-filled when clean.
    /// Internal so tests can drive it without a dispatcher.
    /// </summary>
    internal async Task HandleSyncLocalChangesAsync(IReadOnlyCollection<SyncEntityKey> changed)
    {
        try
        {
            var date = SelectedDate;
            if (_draftDateInEdit != date)
            {
                return; // A load of this date is already in flight and will read the new data itself.
            }

            var draftChanged = changed.Contains(new SyncEntityKey(SyncEntityType.AssociateDraft, SyncEntityIdentity.ForDraft(date)));
            var monthlyChanged = changed.Contains(new SyncEntityKey(SyncEntityType.MonthlyErt, SyncEntityIdentity.ForMonthlyErt(date.Year, date.Month)));
            var overrideChanged = changed.Contains(new SyncEntityKey(SyncEntityType.ErtDateOverride, SyncEntityIdentity.ForErtDateOverride(date)));
            var notesChanged = changed.Any(key => key.EntityType == SyncEntityType.OperationalNote);
            if (!draftChanged && !monthlyChanged && !overrideChanged && !notesChanged)
            {
                return;
            }

            var ertPanelWasOpen = EarlyRideTimeEditor.IsErtEditorOpen;
            var ertPanelClean = !EarlyRideTimeEditor.IsDirty;

            if (PriceEditor.IsDirty)
            {
                _officialDataReloadDeferred = true; // read when the typed price is saved or given up; a save before that is conditional as ever.
            }
            else if (!_isDirty && !_saveInFlight)
            {
                if (await LoadForCleanEditorAsync(date, () => _draftDateInEdit == date && !PriceEditor.IsDirty).ConfigureAwait(true) is not { } workspace)
                {
                    _officialDataReloadDeferred |= PriceEditor.IsDirty;
                }
                else
                {
                    ApplyWorkspaceToFields(workspace); // Closes the ERT panel but never touches its field values.
                    EarlyRideTimeEditor.IsErtEditorOpen = ertPanelWasOpen;
                }
            }

            if (notesChanged && date == SelectedDate)
            {
                await RefreshOperationalNoteSuggestionsAsync(date).ConfigureAwait(true);
            }

            if (ertPanelWasOpen && ertPanelClean && (monthlyChanged || overrideChanged) && date == SelectedDate && !EarlyRideTimeEditor.IsDirty)
            {
                await EarlyRideTimeEditor.LoadErtEditorFieldsAsync(date).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Reload is a convenience; a failure leaves the editor as it was, still protected by its
            // conditional saves.
            _logger?.LogWarning(ex, "Failed to reload the Associate screen after a Personal Sync change.");
        }
    }


    private async Task LoadTemplatePreferenceAsync()
    {
        var preference = await _templatePreferenceStore.LoadAsync().ConfigureAwait(true);

        // Guards against OnSelectedTemplateOptionChanged immediately re-saving the value it was just
        // loaded with — a redundant but otherwise harmless write this avoids purely for cleanliness.
        _isLoadingTemplatePreference = true;
        try
        {
            SelectedTemplateOption = AssociatePassdownTemplateOption.For(preference.Template);
        }
        finally
        {
            _isLoadingTemplatePreference = false;
        }
    }

    /// <summary>Lets a test await the initial template-preference load deterministically instead of racing the constructor's fire-and-forget task.</summary>
    public Task PendingTemplatePreferenceLoad => _pendingTemplatePreferenceLoad;

    /// <summary>Lets a test await the most recently triggered template-preference save deterministically.</summary>
    public Task PendingTemplatePreferenceSave => _pendingTemplatePreferenceSave;

    public IReadOnlyList<AssociatePassdownTemplateOption> TemplateOptions => AssociatePassdownTemplateOption.All;

    /// <summary>
    /// Persists the new choice immediately (spec §15 "should persist locally") — never queued through
    /// the draft autosave debounce, since this is not draft data (spec §17: switching the template
    /// must never mark the draft unsaved or touch <see cref="Workspace"/>).
    /// </summary>
    partial void OnSelectedTemplateOptionChanged(AssociatePassdownTemplateOption value)
    {
        // Phase 33: the preview, Print and Save PDF always use the template Create PDF uses.
        Preview.NotifyContentChanged();

        if (_isLoadingTemplatePreference)
        {
            return;
        }

        _pendingTemplatePreferenceSave = _templatePreferenceStore.SaveAsync(new AssociatePassdownTemplatePreference(value.Value));
    }

    public bool IsBusy => IsLoadingDate || IsCheckingOnline;

    /// <summary>Phase 33: the live PDF preview, Print and Save PDF for the selected date.</summary>
    public PassdownPdfPreviewViewModel Preview { get; }

    private bool _suppressPreviewNotification;

    partial void OnWorkspaceChanged(AssociateWorkspace? value)
    {
        if (!_suppressPreviewNotification)
        {
            // Phase 34B-1: a replaced workspace (date loaded, Check Online, reload) refreshes immediately —
            // the preview's capture still refuses until the selected date's workspace is the one loaded.
            Preview.NotifyWorkspaceReplaced();
        }

        Preview.RefreshCommandStates();
        RefreshPassdownInclusion(); // Phase 42A: a loaded, refreshed or restored workspace.
    }

    partial void OnIsLoadingDateChanged(bool value) => Preview.RefreshCommandStates();

    partial void OnIsCheckingOnlineChanged(bool value) => Preview.RefreshCommandStates();

    /// <summary>
    /// Phase 33: what the preview, Print and Save PDF build from — the editor's current fields applied to
    /// the loaded workspace in memory (exactly what Copy for Teams reads), so unsaved edits are included
    /// without saving them. Nothing while the selected date's workspace is not loaded yet.
    /// </summary>
    private PassdownPdfCapture CapturePreviewRequest()
    {
        if (Workspace is not { } workspace || workspace.OperatingDate != SelectedDate)
        {
            return PassdownPdfCapture.Waiting("Loading this date's preview…");
        }

        if (!_weatherOutlookPreferenceLoaded)
        {
            // Phase 37F follow-up: the saved Include Weather Outlook choice is not known yet (first moments after start).
            _previewWaitedForWeatherOutlookPreference = true;
            return PassdownPdfCapture.Waiting("Loading this date's preview…");
        }

        var effective = _draftDateInEdit == workspace.OperatingDate ? WithDraftApplied(workspace, BuildDraft()) : workspace;
        return PassdownPdfCapture.Ready(new PassdownPdfRequest(effective, workspace.OperatingDate, SelectedTemplateOption.Value)
        {
            // Phase 37F: one immutable Weather Outlook per capture, for this workspace's own date and hours.
            Weather = CaptureWeatherOutlook(effective),
        });
    }

    /// <summary>
    /// Phase 37F: the PDF Weather Outlook for <paramref name="workspace"/> from the monitor's cached snapshot (null without
    /// weather). The follow-up's "Include Weather Outlook" is read in the same capture, so the setting and the weather of
    /// one generation always belong together; when it is off nothing is read and the PDF has no weather.
    /// </summary>
    private PdfWeatherOutlook? CaptureWeatherOutlook(AssociateWorkspace workspace) =>
        IncludeWeatherOutlook ? PassdownWeatherOutlookSource.For(_weatherMonitor?.Current, workspace, _clock.UtcNow) : null;

    /// <summary>
    /// Phase 37F follow-up: whether Passdown PDFs (preview, Print, Save PDF, Create PDF) include the Weather Outlook. A
    /// device preference saved on this computer (default on); never draft data, so changing it never marks the draft
    /// unsaved, and it refreshes the preview through the existing scheduling.
    /// </summary>
    [ObservableProperty]
    public partial bool IncludeWeatherOutlook { get; set; } = PassdownWeatherOutlookPreferences.BuiltIn.IncludeWeatherOutlook;

    /// <summary>Lets a test await the initial Weather Outlook preference load.</summary>
    public Task PendingWeatherOutlookPreferenceLoad { get; private set; } = Task.CompletedTask;

    /// <summary>Lets a test await the most recent Weather Outlook preference save.</summary>
    public Task PendingWeatherOutlookPreferenceSave { get; private set; } = Task.CompletedTask;

    partial void OnIncludeWeatherOutlookChanged(bool value)
    {
        // The preview, Print, Save PDF and Create PDF all capture this setting with the next generation.
        Preview.NotifyContentChanged();

        if (_isLoadingWeatherOutlookPreference)
        {
            return;
        }

        // Phase 37D: the shared preference saves it (once) and Settings follows the same value.
        _weatherOutlookPreference.IncludeWeatherOutlook = value;
        PendingWeatherOutlookPreferenceSave = _weatherOutlookPreference.PendingSave;
    }

    private bool _previewWaitedForWeatherOutlookPreference;
    private bool _weatherOutlookPreferenceLoaded;

    private async Task LoadWeatherOutlookPreferenceAsync()
    {
        try
        {
            await _weatherOutlookPreference.PendingLoad.ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "Loading the Include Weather Outlook preference failed; using the default.");
        }

        ApplyWeatherOutlookPreference(_weatherOutlookPreference.IncludeWeatherOutlook, initialLoad: true);
    }

    /// <summary>Phase 37D: a change made elsewhere (Settings) shows here at once and refreshes the preview; it is not saved again.</summary>
    private void OnSharedWeatherOutlookPreferenceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PassdownWeatherOutlookSettingsViewModel.IncludeWeatherOutlook) && _weatherOutlookPreferenceLoaded)
        {
            ApplyWeatherOutlookPreference(_weatherOutlookPreference.IncludeWeatherOutlook, initialLoad: false);
        }
    }

    private void ApplyWeatherOutlookPreference(bool include, bool initialLoad)
    {
        var changed = include != IncludeWeatherOutlook;
        _weatherOutlookPreferenceLoaded = true; // captures may proceed from here on (set before the change notifies)
        _isLoadingWeatherOutlookPreference = true;
        try
        {
            IncludeWeatherOutlook = include; // a change refreshes the preview itself
        }
        finally
        {
            _isLoadingWeatherOutlookPreference = false;
        }

        if (initialLoad && !changed && _previewWaitedForWeatherOutlookPreference)
        {
            // A preview capture was held back while the choice loaded: build it now (the same immediate refresh as a
            // loaded workspace).
            Preview.NotifyWorkspaceReplaced();
        }

        if (initialLoad)
        {
            _previewWaitedForWeatherOutlookPreference = false;
        }
    }

    /// <summary>
    /// A <see cref="DateTime"/>-shaped view of <see cref="SelectedDate"/> for Avalonia's
    /// <c>CalendarDatePicker</c> (spec §10.2's "professional Windows control" with a calendar
    /// flyout), which has no <see cref="DateOnly"/>-typed <c>SelectedDate</c>. Setting it goes
    /// through the same <see cref="SelectedDate"/> setter as every other date change, so it is
    /// still exactly one local-only load path (spec §6.3) — this is purely a binding-shape
    /// adapter, not a second way to change the date.
    /// </summary>
    public DateTime? SelectedDateForPicker
    {
        get => SelectedDate.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (value is { } picked)
            {
                _ = GoToDateAsync(DateOnly.FromDateTime(picked.Date));
            }
        }
    }

    /// <summary>
    /// Phase 21B: the date header's text ("Friday, October 16, 2026" plus a Today/Yesterday/Tomorrow
    /// label), always relative to the Eastern operational date read at the moment it is shown.
    /// </summary>
    public AssociateDateNavigationPresentation DateNavigation => AssociateDateNavigationPresentation.Build(SelectedDate, EasternToday);

    /// <summary>
    /// Phase 21B: whether the calendar popup's built-in "today" marker (which follows the host's local
    /// date) may be shown — only when the host date agrees with the Eastern operational date.
    /// </summary>
    public bool IsCalendarTodayHighlighted =>
        AssociateDateNavigationPresentation.ShouldHighlightHostToday(_clock.UtcNow, TimeZoneInfo.Local, EasternToday);

    /// <summary>
    /// Phase 21B: re-reads "today" for the date header (e.g. when the calendar popup opens after the
    /// Eastern date has rolled over). Changes nothing else — never loads or retrieves.
    /// </summary>
    public void RefreshTodayIndicators()
    {
        OnPropertyChanged(nameof(DateNavigation));
        OnPropertyChanged(nameof(IsCalendarTodayHighlighted));
    }

    public bool HasWorkspace => Workspace is not null;

    /// <summary>
    /// Re-runs <see cref="ParkHoursCalculator.Calculate"/> against the workspace's official inputs
    /// plus whatever override fields are currently in the editable form (spec §8.2's "recalculate
    /// immediately when the manager changes the override") — never a save round-trip, and never a
    /// second, ViewModel-owned copy of the -30/-45 minute rule. Shared by <see cref="ParkHours"/> and
    /// the Phase 13F Early Ride Time derived-start properties below, so ERT/North Gate can never
    /// disagree with the Park Hours panel or with each other.
    /// </summary>
    private AssociateParkHoursView? LiveParkHours
    {
        get
        {
            if (Workspace is not { } workspace)
            {
                return null;
            }

            return RecomputeParkHours(
                workspace.ParkHours,
                ManualHoursOverrideEnabled, _manualOpeningTime, _manualClosingTime,
                PrivateBuyoutEnabled, _privateBuyoutOpeningTime, _privateBuyoutClosingTime,
                _northGateOverride, _avenueOverride);
        }
    }

    public ParkHoursPresentation? ParkHours => LiveParkHours is { } live ? ParkHoursPresentation.Build(live) : null;

    /// <summary>"September 2026" — the Associate-selected date's month/year (Phase 17B spec Part 6/7), used by the effective-ERT "Not configured for ..." message. The Early Ride Time panel names its own <see cref="EarlyRideTimeEditorViewModel.TargetMonthLabel"/>.</summary>
    public string SelectedMonthLabel => SelectedDate.ToString("MMMM yyyy", PresentationCulture.UnitedStates);

    private EffectiveErt EffectiveEarlyRideTime => Workspace?.EarlyRideTime ?? EffectiveErt.NotConfigured;

    public bool EarlyRideTimeIsConfigured => EffectiveEarlyRideTime.Kind == EffectiveErtKind.Configured;

    public bool EarlyRideTimeIsNotConfigured => EffectiveEarlyRideTime.Kind == EffectiveErtKind.NotConfigured;

    public bool EarlyRideTimeIsNoErt => EffectiveEarlyRideTime.Kind == EffectiveErtKind.NoErt;

    /// <summary>Whether the selected date's effective ERT came from a date override rather than the monthly default (Phase 17B spec Part 12) — drives the "Date override" caption and which action ("Override for this date" vs. "Remove override") the panel offers.</summary>
    public bool EarlyRideTimeIsOverride => EffectiveEarlyRideTime.Source == EffectiveErtSource.Override;

    /// <summary>
    /// The compact effective-ERT line (Phase 17B spec Part 12; revised Phase 17D §2 — rides only,
    /// never a start time) — built entirely from <see cref="Workspace"/>'s already-resolved
    /// <see cref="AssociateWorkspace.EarlyRideTime"/>, the same value the Dashboard/PDF/finalized
    /// snapshot read; this view never derives ERT from park hours (spec Part 1/31) or fabricates a
    /// value for <see cref="EffectiveErtKind.NotConfigured"/> (spec Part 6).
    /// </summary>
    public string EarlyRideTimeStatusText => EffectiveEarlyRideTime.Kind switch
    {
        EffectiveErtKind.NotConfigured => $"Not configured for {SelectedMonthLabel}",
        EffectiveErtKind.NoErt => "None",
        _ => EffectiveEarlyRideTime.Rides.Count > 0
            ? string.Join(", ", EffectiveEarlyRideTime.Rides)
            : "Configured",
    };

    /// <summary>
    /// Re-runs <see cref="ParkHoursCalculator.Calculate"/> against <paramref name="official"/>'s raw
    /// inputs plus whichever override values are supplied, returning an updated view with only
    /// <see cref="AssociateParkHoursView.Effective"/> replaced. Shared by the live <see cref="ParkHours"/>
    /// display and by <see cref="SaveDraftNowAsync"/> — both need the exact same recalculation, so
    /// there is exactly one place that runs it, never two copies that could drift out of sync.
    /// </summary>
    private static AssociateParkHoursView RecomputeParkHours(
        AssociateParkHoursView official,
        bool manualOverrideEnabled, TimeOnly? manualOpening, TimeOnly? manualClosing,
        bool privateBuyoutEnabled, TimeOnly? buyoutOpening, TimeOnly? buyoutClosing,
        TimeOnly? northGateOverride, TimeOnly? avenueOverride)
    {
        var effective = ParkHoursCalculator.Calculate(
            official.OfficialIsClosed, official.OfficialOpening, official.OfficialClosing,
            manualOverrideEnabled, manualOpening, manualClosing,
            privateBuyoutEnabled, buyoutOpening, buyoutClosing,
            northGateOverride, avenueOverride);

        return official with { Effective = effective };
    }

    /// <summary>
    /// Soft, non-blocking range check (spec Phase 13A finding, preserved unchanged by Phase 13E Part
    /// M — <see cref="ParkHoursCalculator"/> itself has no ordering rule at all, so treating this as a
    /// hard block would be inventing new domain semantics without evidence, and could wrongly reject a
    /// genuine overnight closing time). Distinct from <see cref="ManualOpeningTimeError"/>/
    /// <see cref="ManualClosingTimeError"/>, which guard unparseable/missing text — this only fires
    /// once both times are individually valid.
    /// </summary>
    public string? ManualHoursWarningText =>
        ManualHoursOverrideEnabled && _manualOpeningTime is { } manualOpen && _manualClosingTime is { } manualClose && manualClose <= manualOpen
            ? "Closing time must be later than opening time."
            : null;

    public string? PrivateBuyoutHoursWarningText =>
        PrivateBuyoutEnabled && _privateBuyoutOpeningTime is { } buyoutOpen && _privateBuyoutClosingTime is { } buyoutClose && buyoutClose <= buyoutOpen
            ? "Closing time must be later than opening time."
            : null;

    /// <summary>
    /// Combines the current parser error (if the typed text is syntactically/semantically invalid,
    /// spec Part L) with the "required while enabled" rule (Part R) — blank is fine while Manual Hours
    /// is off, but not once it's on. Never surfaces a raw parser exception (Part L).
    /// </summary>
    public string? ManualOpeningTimeError => _manualOpeningTimeParseError ?? RequiredTimeError(ManualHoursOverrideEnabled, _manualOpeningTime);

    public string? ManualClosingTimeError => _manualClosingTimeParseError ?? RequiredTimeError(ManualHoursOverrideEnabled, _manualClosingTime);

    public string? PrivateBuyoutOpeningTimeError => _privateBuyoutOpeningTimeParseError ?? RequiredTimeError(PrivateBuyoutEnabled, _privateBuyoutOpeningTime);

    public string? PrivateBuyoutClosingTimeError => _privateBuyoutClosingTimeParseError ?? RequiredTimeError(PrivateBuyoutEnabled, _privateBuyoutClosingTime);

    private static string? RequiredTimeError(bool sectionEnabled, TimeOnly? committedValue) =>
        sectionEnabled && committedValue is null ? OperationalTimeParser.InvalidTimeMessage : null;

    public IReadOnlyList<DailyFeatureTypeOption> DailyFeatureTypeOptions => DailyFeatureTypeOption.All;

    public bool HasProductSections => ProductSections.Count > 0;

    /// <summary>
    /// Phase 21A: shown on the Products section for a past date — either that only prices recorded for
    /// that date are listed, or <see cref="HistoricalPricingPolicy.UnavailableMessage"/> when none were.
    /// Null for today/future dates. Rebuilt with <see cref="ProductSections"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHistoricalPricingNotice))]
    public partial string? HistoricalPricingNotice { get; set; }

    public bool HasHistoricalPricingNotice => HistoricalPricingNotice is not null;

    // ------------------------------------------------------------------ Phase 31: seasons and deals

    /// <summary>
    /// Phase 31: the selected date's official season shown above "Also print". Rebuilt from
    /// the composed workspace on every load (date change, Check Online, newer official data) — never
    /// from a live edit, so unticking an option never makes it vanish mid-edit.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeasonContext))]
    [NotifyPropertyChangedFor(nameof(ShowHauntedOption))]
    [NotifyPropertyChangedFor(nameof(HauntedSeasonNote))]
    [NotifyPropertyChangedFor(nameof(HasHauntedSeasonNote))]
    public partial SeasonContextPresentation? SeasonContext { get; private set; }

    public bool HasSeasonContext => SeasonContext is not null;

    /// <summary>Whether the seasonal "SCarowinds / Haunt" option is offered for the selected date (true when unknown).</summary>
    public bool ShowHauntedOption => SeasonContext?.ShowHauntedOption ?? true;

    public string? HauntedSeasonNote => SeasonContext?.HauntedNote;

    public bool HasHauntedSeasonNote => HauntedSeasonNote is not null;

    /// <summary>Phase 31: current-catalog products whose seasonal event has ended — listed apart, never as current, never exported.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPastSeasonProducts))]
    [NotifyPropertyChangedFor(nameof(PastSeasonHeaderText))]
    public partial IReadOnlyList<PastSeasonProductViewModel> PastSeasonProducts { get; private set; } = [];

    public bool HasPastSeasonProducts => PastSeasonProducts.Count > 0;

    public string PastSeasonHeaderText => $"Past-season offers — not current ({PastSeasonProducts.Count})";

    /// <summary>Phase 32: the Products screen's Pass Perks panel (null when no Pass Perks service is available, e.g. in tests).</summary>
    public PassPerksPanelViewModel? PassPerks { get; }

    public bool HasPassPerksPanel => PassPerks is not null;

    /// <summary>Phase 31: the Deals panel is shown only when the deals service is available (the desktop app always provides it).</summary>
    public bool HasDealsPanel => _dealsService is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentDeals))]
    public partial IReadOnlyList<DealItemViewModel> CurrentDeals { get; private set; } = [];

    public bool HasCurrentDeals => CurrentDeals.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpcomingDeals))]
    public partial IReadOnlyList<DealItemViewModel> UpcomingDeals { get; private set; } = [];

    public bool HasUpcomingDeals => UpcomingDeals.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviouslyVerifiedDeals))]
    [NotifyPropertyChangedFor(nameof(PreviouslyVerifiedDealsHeaderText))]
    public partial IReadOnlyList<DealItemViewModel> PreviouslyVerifiedDeals { get; private set; } = [];

    public bool HasPreviouslyVerifiedDeals => PreviouslyVerifiedDeals.Count > 0;

    public string PreviouslyVerifiedDealsHeaderText => $"Previously verified — not re-confirmed ({PreviouslyVerifiedDeals.Count})";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExpiredDeals))]
    [NotifyPropertyChangedFor(nameof(ExpiredDealsHeaderText))]
    public partial IReadOnlyList<DealItemViewModel> ExpiredDeals { get; private set; } = [];

    public bool HasExpiredDeals => ExpiredDeals.Count > 0;

    public string ExpiredDealsHeaderText => $"Expired and past offers ({ExpiredDeals.Count})";

    [ObservableProperty]
    public partial string DealsStatusText { get; private set; } = "Deals not checked yet.";

    [ObservableProperty]
    public partial bool IsDealsStatusWarning { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDealsEmptyText))]
    public partial string? DealsEmptyText { get; private set; } = "Deals not checked yet.";

    public bool HasDealsEmptyText => DealsEmptyText is not null;

    /// <summary>The in-flight (or most recent) deals load, so a test can await it.</summary>
    public Task PendingDealsLoad { get; private set; } = Task.CompletedTask;

    /// <summary>Reads the cached official deals (never online) and applies them; a later load supersedes an earlier one.</summary>
    private void StartDealsLoad()
    {
        PassPerks?.StartLoad();

        if (_importantDetailsService is not null)
        {
            var detailsGeneration = ++_importantDetailsLoadGeneration;
            PendingImportantDetailsLoad = LoadImportantDetailsAsync(detailsGeneration);
        }

        if (_dealsService is null)
        {
            return;
        }

        var generation = ++_dealsLoadGeneration;
        PendingDealsLoad = LoadDealsAsync(generation);
    }

    private int _importantDetailsLoadGeneration;

    /// <summary>Phase 31B: the in-flight (or most recent) Important Details load, so a test can await it.</summary>
    public Task PendingImportantDetailsLoad { get; private set; } = Task.CompletedTask;

    /// <summary>Phase 31B: reads the cached official product details (never online) and applies them to the current rows.</summary>
    private async Task LoadImportantDetailsAsync(int generation)
    {
        ProductImportantDetailsIndex index;
        try
        {
            index = await _importantDetailsService!.GetIndexAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "The cached official product details could not be read.");
            index = ProductImportantDetailsIndex.Empty;
        }

        if (generation != _importantDetailsLoadGeneration)
        {
            return;
        }

        _importantDetailsIndex = index;
        foreach (var row in ProductSections.SelectMany(section => section.Products))
        {
            row.ApplyImportantDetails(index.Find(row.Product), _externalLinkLauncher);
        }
    }

    private async Task LoadDealsAsync(int generation)
    {
        DealsOverview overview;
        try
        {
            overview = await _dealsService!.GetOverviewAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "The cached official deals could not be read.");
            overview = DealsOverview.NotChecked;
        }

        if (generation != _dealsLoadGeneration)
        {
            return;
        }

        var presentation = DealsPresentation.Build(overview);
        CurrentDeals = presentation.Current.Select(item => new DealItemViewModel(item, _externalLinkLauncher, OfficialDetails.Open)).ToList();
        UpcomingDeals = presentation.Upcoming.Select(item => new DealItemViewModel(item, _externalLinkLauncher, OfficialDetails.Open)).ToList();
        PreviouslyVerifiedDeals = presentation.PreviouslyVerified.Select(item => new DealItemViewModel(item, _externalLinkLauncher, OfficialDetails.Open)).ToList();
        ExpiredDeals = presentation.Expired.Select(item => new DealItemViewModel(item, _externalLinkLauncher, OfficialDetails.Open)).ToList();
        DealsStatusText = presentation.StatusText;
        IsDealsStatusWarning = presentation.IsStatusWarning;
        DealsEmptyText = presentation.EmptyStateText;
    }

    /// <summary>
    /// Phase 20A: asks the app shell to open the read-only Season Price History screen — with a
    /// product key from a tracked row's "Price history" action, or null from the Products section's
    /// general entry point (which also reaches retired products). Navigation only; no retrieval.
    /// </summary>
    public event EventHandler<string?>? PriceHistoryRequested;

    /// <summary>Phase 31C: the in-app View details dialog shared by every product and deal row (display only).</summary>
    public OfficialDetailsDialogViewModel OfficialDetails { get; }

    [RelayCommand]
    private void OpenPriceHistory() => PriceHistoryRequested?.Invoke(this, null);

    private void RequestPriceHistory(string productKey) => PriceHistoryRequested?.Invoke(this, productKey);

    public bool HasCustomProducts => CustomProducts.Count > 0;

    public SaveStatusPresentation? SaveStatus => Workspace is { } workspace ? SaveStatusPresentation.Build(workspace.SaveStatus) : null;

    /// <summary>The footer's actual text: the in-progress autosave state when there is one, otherwise the last persisted <see cref="SaveStatus"/> (spec §8.3/§10.3's "Saved locally at 2:14 PM").</summary>
    public string SaveStatusText => AutosaveState switch
    {
        AssociateAutosaveState.Saving => "Saving…",
        AssociateAutosaveState.Unsaved => "Unsaved changes",
        AssociateAutosaveState.SaveFailed => "Save failed — changes not saved",
        _ => SaveStatus?.Text ?? "Not saved yet",
    };

    /// <summary>
    /// The in-flight (or most recently finished) local load, so a test can await it deterministically
    /// instead of racing the fire-and-forget task <see cref="OnSelectedDateChanged"/> starts. The
    /// constructor's own initial <see cref="SelectedDate"/> assignment goes through this exact same
    /// path — there is no separate "initial load" method — so production startup issues exactly one
    /// local load, not two.
    /// </summary>
    public Task PendingLoad => _pendingLoad;

    /// <summary>The in-flight (or most recently finished) debounced autosave, so a test can await a scheduled save deterministically instead of racing it.</summary>
    public Task PendingAutosave => _pendingAutosave;

    /// <summary>
    /// Spec §6.3 "fast date changes": every date change — including the very first one, via the
    /// constructor's initial assignment — runs through this single local-only path. It never calls
    /// <see cref="IAssociatePassdownService.CheckAssociateDateOnlineAsync"/> or anything else that
    /// could reach the network. Spec Part H: the previous date's pending edits are flushed/saved
    /// before the new date's workspace is composed and applied.
    /// </summary>
    /// <summary>Today's operational date: the park's Eastern calendar date at this moment, never the host machine's local date.</summary>
    public DateOnly EasternToday => DateOnly.FromDateTime(EasternTimeZone.ConvertFromUtc(_clock.UtcNow).DateTime);

    /// <summary>
    /// Phase 21A: Dashboard's "Open Passdown" always lands on today's Eastern date — read at click
    /// time, so a date rollover since the last load is honored. Goes through the ordinary
    /// <see cref="SelectedDate"/> path (unsaved edits on the previous date are flushed first); when
    /// today is already selected nothing reloads, so there is no redundant load or check. Returns
    /// true when the date changed. Calendar and History routes keep their explicit dates.
    /// </summary>
    public bool SelectEasternToday() => SelectEasternToday("Dashboard Open Passdown");

    private bool SelectEasternToday(string trigger)
    {
        var today = EasternToday;
        if (SelectedDate == today)
        {
            // Already today: nothing reloads, but the header's Today label may need to catch up with a
            // rollover that happened while this date stayed selected.
            RefreshTodayIndicators();
            return false;
        }

        _logger?.LogInformation("{Trigger} reset the Associate date from {PreviousDate} to today ({Today}).", trigger, SelectedDate, today);
        _ = GoToDateAsync(today);
        return SelectedDate == today;
    }

    /// <summary>
    /// Phase 21B: the date header's Today button — the same path as Dashboard → Open Passdown: today's
    /// Eastern date read at click time, unsaved edits flushed by the ordinary date switch, and no
    /// reload or retrieval when today is already selected.
    /// </summary>
    [RelayCommand]
    private void GoToToday() => SelectEasternToday("Associate Today");

    partial void OnSelectedDateChanged(DateOnly value)
    {
        PriceEditor?.CancelIfOpen(); // Phase 35C: an open price edit belongs to the previous date — discarded, never saved.

        // Phase 33: the page on screen belongs to the previous date — cleared at once, never shown as this one's.
        Preview.NotifySelectedDateChanged();
        Preview.ClearActionMessage();
        RefreshPassdownInclusion(); // Phase 42A: never the previous date's counts.

        if (_isRestoringSelectedDate)
        {
            Preview.NotifyWorkspaceReplaced(); // the restored date's workspace is still loaded — rebuild its preview now.
            return; // Phase 23A: a blocked switch putting the date back — the editor never left it.
        }

        CopyMessage = null; // a "copied" confirmation belongs to the date it was copied from.
        MorningMessage.NotifyDateChanged(); // Phase 39: an open Morning Message belongs to the previous date.
        GuestShows.NotifyDateChanged(); // Phase 41A: an open Print Shows belongs to the previous date.
        CancelAutomaticDateCheck(); // Phase 19A: an automatic check of the previous date is superseded.
        _pendingLoad = SwitchDateAsync(value);
    }

    private async Task SwitchDateAsync(DateOnly newDate)
    {
        if (EarlyRideTimeEditor.HoldsRefusedText && _draftDateInEdit is { } shown && shown != newDate)
        {
            BlockDateSwitch(newDate, DateSwitchBlockedByErtMessage);
            return;
        }

        if (!await FlushPendingAutosaveAsync().ConfigureAwait(true))
        {
            BlockDateSwitch(newDate);
            return;
        }

        if (SelectedDate != newDate)
        {
            return; // a newer date was selected while the edits were being saved; its own switch loads it.
        }

        await LoadDateAsync(newDate).ConfigureAwait(true);
    }

    /// <summary>
    /// Phase 23A: loading <paramref name="newDate"/> would replace the unsaved edits on screen with its stored
    /// draft, so the switch is refused instead: the editor stays on the date it was editing, with
    /// every edit intact, until a save succeeds. Only restored when no newer switch superseded
    /// this one meanwhile.
    /// </summary>
    private void BlockDateSwitch(DateOnly newDate, string message = DateSwitchBlockedMessage)
    {
        if (_draftDateInEdit is { } previous && SelectedDate == newDate && previous != newDate)
        {
            _isRestoringSelectedDate = true;
            try
            {
                SelectedDate = previous;
            }
            finally
            {
                _isRestoringSelectedDate = false;
            }

            if (EarlyRideTimeEditor.TargetDate != previous)
            {
                EarlyRideTimeEditor.CloseForWorkspaceReplacement(); // opened for the refused date while it was loading.
            }
        }

        SaveBlockedMessage = message;
        _officialDataReloadDeferred = true; // whatever changed for the restored date meanwhile is read after its next save.
    }

    /// <summary>
    /// Reads <paramref name="date"/>'s stored workspace so that it can replace what is on screen without losing anything:
    /// edits made before or during the read are saved first, to the date their fields belong to, and the read is
    /// repeated. Null when <paramref name="isWanted"/> no longer holds, or when edits could not be saved — the editor must
    /// then stay as it is.
    /// </summary>
    private async Task<AssociateWorkspace?> LoadForEditorAsync(DateOnly date, Func<bool> isWanted)
    {
        while (await FlushPendingAutosaveAsync().ConfigureAwait(true) && isWanted())
        {
            var version = _editorVersion;
            var workspace = await _service.LoadAssociateDateAsync(date).ConfigureAwait(true);
            if (!isWanted())
            {
                return null;
            }

            if (version == _editorVersion && !_saveInFlight)
            {
                return workspace;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads <paramref name="date"/>'s stored workspace to replace an editor without unsaved edits, or null when the date is no
    /// longer selected, there are unsaved edits, or <paramref name="mayReplace"/> no longer holds. Text typed <em>and</em> saved during the
    /// read leaves the editor clean but the read outdated, so then the stored workspace is read again.
    /// </summary>
    private async Task<AssociateWorkspace?> LoadForCleanEditorAsync(DateOnly date, Func<bool> mayReplace)
    {
        while (true)
        {
            var version = _editorVersion;
            var workspace = await _service.LoadAssociateDateAsync(date).ConfigureAwait(true);
            if (date != SelectedDate || _isDirty || _saveInFlight || !mayReplace())
            {
                return null;
            }

            if (version == _editorVersion)
            {
                return workspace;
            }
        }
    }

    private async Task LoadDateAsync(DateOnly date)
    {
        var version = ++_loadVersion;
        IsLoadingDate = true;
        LoadErrorMessage = null;
        SyncConflictMessage = null;
        NoteChangeMessage = null;
        try
        {
            bool IsWanted() => version == _loadVersion && date == SelectedDate;
            if (await LoadForEditorAsync(date, IsWanted).ConfigureAwait(true) is not { } workspace)
            {
                if (IsWanted())
                {
                    BlockDateSwitch(date); // text typed while this date was loading could not be saved.
                }

                return; // otherwise a newer date was selected before this one finished composing.
            }

            if (_draftDateInEdit is { } shown && shown != date && WouldLoseText(shown))
            {
                BlockDateSwitch(date, DateSwitchBlockedByTextMessage); // typed while this date was loading.
                return;
            }

            var holdsErtText = EarlyRideTimeEditor.IsDirty && EarlyRideTimeEditor.TargetDate == date; // typed while this date was loading.
            ApplyWorkspaceToFields(workspace);
            EarlyRideTimeEditor.IsErtEditorOpen = holdsErtText;
            _officialDataReloadDeferred = false;
            await RefreshOperationalNoteSuggestionsAsync(date).ConfigureAwait(true);

            // Phase 19A: cached data is already on screen; only now consider a quiet online check.
            if (version == _loadVersion)
            {
                StartAutomaticDateCheck(date);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Failed to load the local Associate draft/cache for {OperatingDate}.", date);
            // Text typed while the load was failing still belongs to the previous date: saved there before the editor is emptied.
            if (version == _loadVersion && !await FlushPendingAutosaveAsync().ConfigureAwait(true))
            {
                BlockDateSwitch(date);
            }
            else if (version == _loadVersion && _draftDateInEdit is { } shown && shown != date && WouldLoseText(shown))
            {
                BlockDateSwitch(date, DateSwitchBlockedByTextMessage);
            }
            else if (version == _loadVersion)
            {
                LoadErrorMessage = "This date could not be loaded from your saved information. Try selecting it again.";

                // Phase 15C: a failed load must not leave the previous date's workspace looking
                // "current" for SelectedDate. Two concrete risks this closes: (1) ScheduleAutosave
                // reads _draftDateInEdit, not SelectedDate, to decide where an edit is saved — left
                // pointing at the old date, a keystroke made after this failure would silently
                // autosave onto the wrong date's record; clearing it makes ScheduleAutosave a no-op
                // (still marks AutosaveState Unsaved so the associate can see nothing is being
                // saved) until a load actually succeeds. (2) CanCreatePdf/CreatePdfAsync read
                // Workspace directly — left non-null, "Create PDF" would silently stay enabled and
                // generate a PDF for the stale prior date instead of the one currently selected.
                Workspace = null;
                _draftDateInEdit = null;
                _isDirty = false;
                EarlyRideTimeEditor.CloseForWorkspaceReplacement(); // its values belong to the date that is no longer selected.
            }
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoadingDate = false;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheckOnline))]
    private async Task CheckOnlineAsync()
    {
        var date = SelectedDate;
        CancelAutomaticDateCheck(); // Phase 19A: the explicit request runs now, never queued behind the quiet one.
        IsCheckingOnline = true;
        RefreshResultMessage = null;
        RefreshHadFailures = false;
        RefreshStatusMessage = RefreshMessages.InProgressDefault;

        var progress = new Progress<RefreshProgress>(p => RefreshStatusMessage = RefreshMessages.Progress(p));
        var reloadAfterwards = false;
        var checkFinished = false;

        try
        {
            // Part I: persist whatever is currently only sitting in the editable fields first, so
            // the recompose below (which re-reads the saved draft record) reflects it instead of
            // discarding it in favor of stale on-disk state.
            if (!await FlushPendingAutosaveAsync().ConfigureAwait(true))
            {
                // Phase 23A: the recompose below re-reads the stored draft, which would replace the
                // unsaved edits on screen — so nothing is checked (no network request) until they save.
                SaveBlockedMessage = CheckOnlineBlockedMessage;
                return;
            }

            var version = _editorVersion;
            var result = await _service.CheckAssociateDateOnlineAsync(date, progress).ConfigureAwait(true);
            checkFinished = true;

            // The result was composed from the draft saved above. After any later edit, save or date change it is only a
            // sign that official data may be newer: the stored workspace is read again, never put over what came later.
            var workspace = date != SelectedDate ? null
                : version == _editorVersion && !_saveInFlight ? result.Workspace
                : await LoadForEditorAsync(date, () => date == SelectedDate).ConfigureAwait(true);
            if (date != SelectedDate)
            {
                reloadAfterwards = true; // the result, and its message, belong to a date that is no longer on screen.
                return;
            }

            if (workspace is null || PriceEditor.IsDirty)
            {
                _officialDataReloadDeferred = true; // what could not be saved, or is still being typed as a price, stays; the newer data follows.
            }
            else
            {
                // Early Ride Time values are not part of a workspace: an open panel stays open, with its text.
                var ertPanelWasOpen = EarlyRideTimeEditor.IsErtEditorOpen && _draftDateInEdit == date;
                ApplyWorkspaceToFields(workspace);
                EarlyRideTimeEditor.IsErtEditorOpen = ertPanelWasOpen;
            }

            RefreshResultMessage = RefreshMessages.Summary(result.Summary);
            RefreshHadFailures = result.Summary.Failed > 0 || result.Summary.Cancelled > 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Each source already fails independently inside the refresh orchestrator (spec §13) —
            // reaching here means the check itself could not run at all (e.g. no local database
            // access), so the screen must still stay usable with whatever was already loaded.
            _logger?.LogError(ex, "Check Online failed unexpectedly for {OperatingDate}.", date);
            reloadAfterwards = checkFinished || date != SelectedDate; // newer data is stored, only showing it failed; or as above.
            if (date != SelectedDate)
            {
                return;
            }

            RefreshResultMessage = "Could not check online right now. Your saved draft and previously verified information are still available.";
            RefreshHadFailures = true;
        }
        finally
        {
            IsCheckingOnline = false;
            RefreshStatusMessage = null;
            if (reloadAfterwards || _officialDataReloadDeferred)
            {
                // HandleOfficialDataChangedAsync ignores changes while a check runs, but this one can also have brought
                // newer data (catalog prices, a wide refresh) for the date now on screen.
                _pendingOfficialDataReload = HandleOfficialDataChangedAsync(new DataChange(DataChangeKind.OfficialData));
            }
        }
    }

    private bool CanCheckOnline() => !IsBusy;

    /// <summary>
    /// Spec Part I: flushes pending edits, builds the PDF from the current workspace, and hands the
    /// bytes to the native save-file picker. A cancelled picker is treated as normal (no message);
    /// only an actual failure produces user-facing text, and any unexpected exception is caught so
    /// the screen never crashes mid-export.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCreatePdf))]
    private async Task CreatePdfAsync()
    {
        var date = SelectedDate;
        IsExportingPdf = true;
        PdfExportMessage = null;
        try
        {
            // Phase 37F follow-up: Create PDF uses the saved Include Weather Outlook choice, never the default.
            await PendingWeatherOutlookPreferenceLoad.ConfigureAwait(true);

            if (!await FlushPendingAutosaveAsync().ConfigureAwait(true))
            {
                // Phase 23A: the PDF is built from the saved workspace, which does not hold the edits on
                // screen — never hand out a PDF that silently omits them.
                SaveBlockedMessage = PdfBlockedMessage;
                return;
            }

            if (Workspace is not { } workspace || workspace.OperatingDate != date)
            {
                return; // the date changed, or is still loading: never a PDF of another date than the one shown when it was asked for.
            }

            var result = _pdfExportService.GeneratePdf(workspace, DateTimeOffset.Now, SelectedTemplateOption.Value, CaptureWeatherOutlook(workspace));

            // Phase 13D Part AA/AB: reflects the real generated page count whenever a document was
            // actually produced — including an overflow that still generated onto extra pages.
            // Never overwritten by a validation failure that produced nothing (PageCount 0), so a
            // stale-but-real prior warning is not silently cleared by an unrelated failure.
            if (result.PageCount > 0)
            {
                PdfPageCount = result.PageCount;
            }

            if (result.PdfBytes is not { } pdfBytes)
            {
                _logger?.LogWarning("Associate PDF failed validation for {OperatingDate}: {Status}", workspace.OperatingDate, result.Preflight.Status);
                PdfExportMessage = result.Preflight.Reasons.Count > 0
                    ? string.Join(" ", result.Preflight.Reasons)
                    : "The PDF could not be created for this date yet.";
                return;
            }

            var fileName = PassdownPdfPreviewViewModel.SuggestedFileName(workspace.OperatingDate); // Phase 33: shared with Save PDF
            var saveResult = await _pdfSavePicker.SaveAsync(pdfBytes, fileName).ConfigureAwait(true);

            PdfExportMessage = saveResult.Outcome switch
            {
                PdfSaveOutcome.Saved => "PDF saved.",
                PdfSaveOutcome.Cancelled => null,
                _ => saveResult.ErrorMessage ?? "The PDF could not be saved. Try again.",
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Create PDF failed unexpectedly for {OperatingDate}.", SelectedDate);
            PdfExportMessage = "The PDF could not be created. Try again.";
        }
        finally
        {
            IsExportingPdf = false;
        }
    }

    private bool CanCreatePdf() => HasWorkspace && !IsBusy && !IsExportingPdf;

    /// <summary>
    /// Phase 18F: copies Teams-friendly plain text for the currently open date. Built from the same
    /// <see cref="AssociatePassdownDocumentModelBuilder"/> model the PDF renders — over the current
    /// editable fields projected onto <see cref="Workspace"/> in memory (<see cref="WithDraftApplied"/>)
    /// — so copied pricing follows the PDF's section/product selections exactly. Never retrieves,
    /// refreshes, saves, finalizes, or changes the selected date; a clipboard failure is logged and
    /// reported as a short message, never thrown.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCopyForTeams))]
    private async Task CopyForTeamsAsync(AssociateTeamsCopyKind kind)
    {
        CopyMessage = null;
        CopyMessageIsError = false;

        if (Workspace is not { } workspace || workspace.OperatingDate != SelectedDate)
        {
            return; // the selected date is still loading: never copy the previous one under its name.
        }

        var effective = _draftDateInEdit == workspace.OperatingDate ? WithDraftApplied(workspace, BuildDraft()) : workspace;
        var model = AssociatePassdownDocumentModelBuilder.Build(effective, DateTimeOffset.Now);
        var text = AssociateTeamsTextFormatter.Format(model, kind);

        if (text is null)
        {
            CopyMessage = "No pricing selected";
            return;
        }

        try
        {
            await _clipboardService.SetTextAsync(text).ConfigureAwait(true);
            CopyMessage = kind switch
            {
                AssociateTeamsCopyKind.OperationsSummary => "Operations summary copied",
                AssociateTeamsCopyKind.TodaysPricing => "Today's pricing copied",
                _ => AssociateTeamsTextFormatter.FormatPricing(model) is not null
                    ? "Operations and pricing copied"
                    : "Operations summary copied (no pricing selected)",
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Copy for Teams ({CopyKind}) failed for {OperatingDate}.", kind, workspace.OperatingDate);
            CopyMessage = "Couldn't copy to the clipboard. Try again.";
            CopyMessageIsError = true;
        }
    }

    private bool CanCopyForTeams(AssociateTeamsCopyKind kind) => HasWorkspace && !IsBusy;

    /// <summary>Phase 41A: the Print Shows overlay — the guest Shows schedule for the open date (print, save PDF, preview).</summary>
    public GuestShowsPrintViewModel GuestShows { get; }

    /// <summary>
    /// Phase 41A: opens Print Shows for the open date. Reads the date's already-loaded official schedule only; never
    /// retrieves, saves the draft, finalizes or changes the date.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenGuestShows))]
    private Task OpenGuestShowsAsync() => GuestShows.OpenAsync();

    private bool CanOpenGuestShows() => HasWorkspace && !IsBusy;

    /// <summary>Phase 41A: the open date's official show schedule — the one the Shows page lists — or null while no date is loaded.</summary>
    private ShowScheduleView? CaptureGuestShowSchedule() =>
        Workspace is { } workspace && workspace.OperatingDate == SelectedDate ? workspace.ShowSchedule : null;

    /// <summary>Phase 39 (spec §24): the Morning Message for the open date.</summary>
    public MorningMessageViewModel MorningMessage { get; }

    /// <summary>
    /// Phase 39: opens the Morning Message for the open date. Reads the same in-memory model as Copy for Teams (unsaved
    /// edits included); never retrieves, saves the draft, finalizes or changes the date.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenMorningMessage))]
    private Task OpenMorningMessageAsync() => ShowMorningMessagePage?.Invoke() ?? MorningMessage.OpenAsync();

    /// <summary>RC.19: set by the shell, which shows the Morning Message as a page of its own.</summary>
    internal Func<Task>? ShowMorningMessagePage { get; set; }

    private bool CanOpenMorningMessage() => HasWorkspace && !IsBusy;

    /// <summary>
    /// Phase 40 / 40C: the date's saved placement as its picture table — the same builder Placement uses — with the date's
    /// effective park operation from saved data and the location operating rules.
    /// </summary>
    private static async Task<Documents.Placement.PlacementTable?> LoadPlacementTableAsync(IPlacementStore store, IPlacementRulesStore? rulesStore, PlacementHoursSource? hoursSource, DateOnly date)
    {
        var locations = await store.LoadLocationsAsync().ConfigureAwait(true);
        var day = await store.LoadDayAsync(date).ConfigureAwait(true);
        if (day.IsEmpty)
        {
            return null;
        }

        var hours = hoursSource is null
            ? PlacementParkDay.NotChecked
            : (await hoursSource.LoadMonthAsync(date).ConfigureAwait(true)).GetValueOrDefault(date) ?? PlacementParkDay.NotChecked;
        var rules = rulesStore is null ? PlacementRuleSet.Defaults : (await rulesStore.LoadAsync().ConfigureAwait(true)).Rules;
        var table = Documents.Placement.PlacementTableBuilder.Build(date, hours, locations, day, rules);
        return table.IsEmpty ? null : table;
    }

    /// <summary>
    /// The open date's passdown as the PDF would print it now, plus its cached NWS outlook (independent of the PDF's
    /// Include Weather Outlook choice; the Morning Message has its own). Pure read of in-memory state and cached weather.
    /// </summary>
    private MorningMessageSource? CaptureMorningMessageSource()
    {
        if (Workspace is not { } workspace)
        {
            return null;
        }

        var effective = _draftDateInEdit == workspace.OperatingDate ? WithDraftApplied(workspace, BuildDraft()) : workspace;
        var model = AssociatePassdownDocumentModelBuilder.Build(effective, DateTimeOffset.Now);
        var weather = PassdownWeatherOutlookSource.For(_weatherMonitor?.Current, effective, _clock.UtcNow);
        return new MorningMessageSource(workspace.OperatingDate, model, weather);
    }

    /// <summary>
    /// Phase 21B: "More → PDF Style". Sets the same <see cref="SelectedTemplateOption"/> the PDF Style
    /// picker always used, so the saved template preference behaves exactly as before.
    /// </summary>
    [RelayCommand]
    private void SelectTemplate(AssociatePassdownTemplate template) => SelectedTemplateOption = AssociatePassdownTemplateOption.For(template);

    public bool IsClassicTemplateSelected => SelectedTemplateOption.Value == AssociatePassdownTemplate.Classic;

    public bool IsCompactTemplateSelected => SelectedTemplateOption.Value == AssociatePassdownTemplate.Compact;

    public bool IsModernTemplateSelected => SelectedTemplateOption.Value == AssociatePassdownTemplate.Modern;

    [RelayCommand]
    private void PreviousDay() => _ = GoToDateAsync(SelectedDate.AddDays(-1));

    [RelayCommand]
    private void NextDay() => _ = GoToDateAsync(SelectedDate.AddDays(1));

    /// <summary>Adds a blank custom/internal product row (spec Phase 4D Part F) — always draft-local, never given an official-looking id.</summary>
    [RelayCommand]
    private void AddCustomProduct()
    {
        var entry = new CustomProductEntry(Guid.NewGuid().ToString("N"), "New custom item", Price: null, Notes: null, IncludeOnPdf: true);
        CustomProducts.Add(new CustomProductRowViewModel(entry, ScheduleAutosave, RemoveCustomProduct, OpenPriceEditor));
        OnPropertyChanged(nameof(HasCustomProducts));
        ScheduleAutosave();
    }

    private void RemoveCustomProduct(CustomProductRowViewModel row)
    {
        CustomProducts.Remove(row);
        OnPropertyChanged(nameof(HasCustomProducts));
        ScheduleAutosave();
    }

    /// <summary>Explicit inclusion of one persistent Operational Note into the Passdown on screen (Phase 11D Part B/Q).</summary>
    private Task AddOperationalNoteAsync(Guid operationalNoteId) =>
        ChangeSelectedOperationalNotesAsync(operationalNoteId, date => _service.SelectOperationalNoteAsync(date, operationalNoteId), NoteChangeKind.Add);

    /// <summary>Removes a previously selected persistent note from the Passdown on screen (Phase 11D Part AH).</summary>
    private Task RemoveOperationalNoteAsync(Guid operationalNoteId) =>
        ChangeSelectedOperationalNotesAsync(operationalNoteId, date => _service.DeselectOperationalNoteAsync(date, operationalNoteId), NoteChangeKind.Remove);

    /// <summary>
    /// The one deliberate way an already-selected note's frozen copy can change (Phase 11E Part I) —
    /// pulls the source note's current display content in explicitly, never automatically (Part P).
    /// </summary>
    private Task ReplaceOperationalNoteAsync(Guid operationalNoteId) =>
        ChangeSelectedOperationalNotesAsync(operationalNoteId, date => _service.ReplaceOperationalNoteWithCurrentAsync(date, operationalNoteId), NoteChangeKind.Replace);

    /// <summary>
    /// Stores one note change at once (not routed through the debounce timer) for the date whose Passdown is on screen, also while
    /// another date is loading. The service reads, changes and writes the stored draft, so pending edits are saved first and no
    /// autosave may run in between: one that did would put the stored note back to what the editor knew. It waits on
    /// <see cref="_saveSemaphore"/> and then saves text typed meanwhile together with the changed notes
    /// (docs/passdown-text-loss-fix.md, defects 9 and 10).
    /// </summary>
    private async Task ChangeSelectedOperationalNotesAsync(Guid operationalNoteId, Func<DateOnly, Task<AssociateWorkspace>> change, NoteChangeKind kind)
    {
        if (_draftDateInEdit is not { } date)
        {
            return; // no Passdown is on screen (its date failed to load).
        }

        NoteChangeMessage = null; // about an earlier attempt.

        if (!await FlushPendingAutosaveAsync().ConfigureAwait(true))
        {
            SaveBlockedMessage = NoteChangeBlockedMessage; // Phase 23A: a note is never added to a stored draft that lacks the edits on screen.
            return;
        }

        await _saveSemaphore.WaitAsync().ConfigureAwait(true);
        try
        {
            await SettleNoteChangeAsync().ConfigureAwait(true); // an earlier one, whose result could not be read.

            var started = _clock.UtcNow;
            AssociateWorkspace? stored = null;
            try
            {
                stored = await change(date).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError(ex, "Failed to change operational note {OperationalNoteId} for {OperatingDate}.", operationalNoteId, date);
                _editorVersion++; // the change may be stored: whatever was read before it must be read again.
                _unsettledNoteChange = new UnsettledNoteChange(date, operationalNoteId, kind, started, _clock.UtcNow);
            }

            if (stored is null)
            {
                await SettleNoteChangeAsync().ConfigureAwait(true);
            }
            else
            {
                ShowChangedOperationalNotes(operationalNoteId, kind == NoteChangeKind.Remove, stored);
                if (NoteChangeMessage is not null && _noteChangeMessageSubject == (date, operationalNoteId))
                {
                    NoteChangeMessage = null; // an earlier change, settled just now, was not stored; this one has made up for it.
                }
                else if (NoteChangeMessage == NoteChangeFailedMessage)
                {
                    NoteChangeMessage = EarlierNoteChangeFailedMessage; // that one was another note.
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Failed to read the Passdown for {OperatingDate} after a failed note change.", date);
            _noteChangeMessageSubject = (date, _unsettledNoteChange?.NoteId ?? operationalNoteId);
            NoteChangeMessage = date == SelectedDate ? NoteChangeUnconfirmedMessage : NoteChangeOnOtherDateMessage(date);
            if (_draftDateInEdit != date)
            {
                _unsettledNoteChange = null; // another date is on screen, which this must not keep from being saved.
            }

            return;
        }
        finally
        {
            _saveSemaphore.Release();
        }

        if (date == SelectedDate)
        {
            await RefreshOperationalNoteSuggestionsAsync(date).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Puts a stored note change on screen. Only the notes are replaced: every field, unsaved text, its pending autosave and an open
    /// Early Ride Time panel stay as they are. When the stored Passdown differs in more than this change (normally: Personal Sync imported another
    /// version), the fields do not show that version yet: an editor without unsaved edits shows it in full. One with unsaved edits
    /// takes over only the changed note and keeps the version it came from, so that its next save records a conflict instead of
    /// overwriting the import, and each side of that conflict keeps its own notes.
    /// </summary>
    private void ShowChangedOperationalNotes(Guid changedNoteId, bool isRemoval, AssociateWorkspace stored)
    {
        _editorVersion++; // a check, load or reload that read this Passdown before the change must read it again.
        if (_draftDateInEdit != stored.OperatingDate || Workspace is not { } current || current.OperatingDate != stored.OperatingDate)
        {
            return; // another date is on screen; the change is stored where it belongs.
        }

        if (_draftBaseHash is null && stored.DraftContentHash is null)
        {
            return; // nothing was stored for this date, before or now: a failed change of a Passdown that was never saved.
        }

        var draft = current.Draft with
        {
            SelectedOperationalNotes = WithNoteFrom(stored.Draft.SelectedOperationalNotes, current.Draft.SelectedOperationalNotes, changedNoteId, isRemoval),
        };
        if (SyncContentHash.ComputeDraftHash(draft) == stored.DraftContentHash)
        {
            _draftBaseHash = stored.DraftContentHash;
        }
        else if (!_isDirty && !PriceEditor.IsDirty)
        {
            var ertPanelWasOpen = EarlyRideTimeEditor.IsErtEditorOpen;
            ApplyWorkspaceToFields(stored);
            EarlyRideTimeEditor.IsErtEditorOpen = ertPanelWasOpen;
            return;
        }

        var sourceStates = new Dictionary<Guid, OperationalNoteSourceComparisonState>(current.SelectedOperationalNoteSourceStates ?? EmptySourceStates);
        foreach (var (noteId, state) in stored.SelectedOperationalNoteSourceStates ?? EmptySourceStates)
        {
            sourceStates[noteId] = state;
        }

        ShowOperationalNotes(current, draft, sourceStates, stored.SaveStatus);
    }

    /// <summary>Replaces only the notes of the Passdown on screen.</summary>
    private void ShowOperationalNotes(
        AssociateWorkspace current, AssociateDraftPayload draft, IReadOnlyDictionary<Guid, OperationalNoteSourceComparisonState> sourceStates, AssociateSaveStatus saveStatus)
    {
        var shown = current with
        {
            Draft = draft,
            SelectedOperationalNoteSourceStates = sourceStates,
            SaveStatus = saveStatus,
            DraftContentHash = _draftBaseHash,
        };
        SelectedOperationalNotes = BuildSelectedOperationalNoteRows(shown);
        Workspace = shown;
    }

    /// <summary>
    /// Finds out what a failed note change left in the stored Passdown and brings the editor in line with it. The note can be stored
    /// although a later step failed: then the change is taken over, or the next save would undo it and report a conflict that is none.
    /// If it was not stored, the associate is told, and this Passdown keeps its own wording of the note whatever an import made of it.
    /// Throws when the stored Passdown cannot be read; the change then stays unsettled, and no save may run before it is settled.
    /// The caller holds <see cref="_saveSemaphore"/>.
    /// </summary>
    private async Task SettleNoteChangeAsync()
    {
        if (_unsettledNoteChange is not { } change)
        {
            return;
        }

        var stored = await _service.ReadStoredDraftAsync(change.Date).ConfigureAwait(true);
        var isStored = stored is not null && change.IsIn(stored.Draft.SelectedOperationalNotes);
        if (!_isDirty && _draftDateInEdit == change.Date && stored is not null
            && SyncContentHash.ComputeDraftHash(WithNoteChange(change, isStored, stored, Workspace!.Draft)) != stored.ContentHash)
        {
            // Personal Sync imported another version: an editor without unsaved edits shows it in full, as always.
            await TryShowStoredWorkspaceAsync(change.Date).ConfigureAwait(true);
        }

        if (!ReferenceEquals(_unsettledNoteChange, change))
        {
            // A complete workspace was put on screen meanwhile: the notes shown are the stored ones, only the failure is still to be said.
            if (!isStored)
            {
                ShowNoteChangeFailure(change);
            }

            return;
        }

        _unsettledNoteChange = null;
        if (!isStored)
        {
            ShowNoteChangeFailure(change);
        }
        else if (_noteChangeMessageSubject == (change.Date, change.NoteId))
        {
            NoteChangeMessage = null; // it was not certain until now.
        }

        if (!isStored || _draftDateInEdit != change.Date || Workspace is not { } current)
        {
            return;
        }

        var draft = WithNoteChange(change, isStored, stored!, current.Draft);
        if (SyncContentHash.ComputeDraftHash(draft) == stored!.ContentHash)
        {
            _draftBaseHash = stored.ContentHash; // otherwise the next save records the imported version as a conflict.
        }

        var sourceStates = new Dictionary<Guid, OperationalNoteSourceComparisonState>(current.SelectedOperationalNoteSourceStates ?? EmptySourceStates);
        sourceStates.Remove(change.NoteId); // just copied from its source, or no longer included.
        ShowOperationalNotes(current, draft, sourceStates, new AssociateSaveStatus(AssociateSaveState.Saved, stored.SavedAt));
    }

    private void ShowNoteChangeFailure(UnsettledNoteChange change)
    {
        _noteChangeMessageSubject = (change.Date, change.NoteId);
        NoteChangeMessage = change.Date == SelectedDate ? NoteChangeFailedMessage : NoteChangeOnOtherDateMessage(change.Date);
    }

    private static AssociateDraftPayload WithNoteChange(UnsettledNoteChange change, bool isStored, AssociateStoredDraft stored, AssociateDraftPayload shown) => !isStored
        ? shown
        : shown with
        {
            SelectedOperationalNotes = WithNoteFrom(stored.Draft.SelectedOperationalNotes, shown.SelectedOperationalNotes, change.NoteId, change.Kind == NoteChangeKind.Remove),
        };

    /// <summary>Shows the complete stored Passdown when it can be read and nothing was typed meanwhile.</summary>
    private async Task TryShowStoredWorkspaceAsync(DateOnly date)
    {
        try
        {
            var workspace = await _service.LoadAssociateDateAsync(date).ConfigureAwait(true);
            if (PriceEditor.IsDirty)
            {
                _officialDataReloadDeferred = true;
            }
            else if (!_isDirty && _draftDateInEdit == date)
            {
                var ertPanelWasOpen = EarlyRideTimeEditor.IsErtEditorOpen;
                ApplyWorkspaceToFields(workspace);
                EarlyRideTimeEditor.IsErtEditorOpen = ertPanelWasOpen;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "Failed to show the imported Passdown for {OperatingDate}; it stays stored.", date);
        }
    }

    private enum NoteChangeKind
    {
        Add,
        Remove,
        Replace,
    }

    /// <summary>A note change that failed between <paramref name="Started"/> and <paramref name="Ended"/>, while it is not known whether it was stored.</summary>
    private sealed record UnsettledNoteChange(DateOnly Date, Guid NoteId, NoteChangeKind Kind, DateTimeOffset Started, DateTimeOffset Ended)
    {
        /// <summary>
        /// Whether the change is in the stored notes. An Update is recognized by the time its copy was made, not by its wording: another
        /// computer's copy of the note may be there instead.
        /// </summary>
        public bool IsIn(IReadOnlyList<AssociateOperationalNoteSelection> notes)
        {
            var copy = notes.FirstOrDefault(note => note.SourceOperationalNoteId == NoteId);
            return Kind switch
            {
                NoteChangeKind.Add => copy is not null,
                NoteChangeKind.Remove => copy is null,
                _ => copy is not null && copy.SelectedAtUtc >= Started && copy.SelectedAtUtc <= Ended,
            };
        }
    }

    /// <summary>
    /// <paramref name="shown"/> with the one note <paramref name="noteId"/> as it is in <paramref name="stored"/>: replaced in place or added at the
    /// end. A note missing there leaves only when the associate removed it; otherwise an import lacks it, which is not this change.
    /// </summary>
    private static List<AssociateOperationalNoteSelection> WithNoteFrom(
        IReadOnlyList<AssociateOperationalNoteSelection> stored, IReadOnlyList<AssociateOperationalNoteSelection> shown, Guid noteId, bool isRemoval)
    {
        var notes = shown.ToList();
        var index = notes.FindIndex(note => note.SourceOperationalNoteId == noteId);
        if (stored.FirstOrDefault(note => note.SourceOperationalNoteId == noteId) is { } changed)
        {
            if (index >= 0)
            {
                notes[index] = changed;
            }
            else
            {
                notes.Add(changed);
            }
        }
        else if (index >= 0 && isRemoval)
        {
            notes.RemoveAt(index);
        }

        return notes;
    }

    private List<AssociateSelectedOperationalNoteRowViewModel> BuildSelectedOperationalNoteRows(AssociateWorkspace workspace)
    {
        var sourceStates = workspace.SelectedOperationalNoteSourceStates ?? EmptySourceStates;
        return workspace.Draft.SelectedOperationalNotes
            .Select(selection => new AssociateSelectedOperationalNoteRowViewModel(
                AssociateSelectedOperationalNotePresentation.Build(
                    selection, sourceStates.GetValueOrDefault(selection.SourceOperationalNoteId, OperationalNoteSourceComparisonState.Unchanged)),
                RemoveOperationalNoteAsync,
                ReplaceOperationalNoteAsync))
            .ToList();
    }

    /// <summary>
    /// Recomputes <see cref="AvailableOperationalNoteSuggestions"/> for <paramref name="date"/> —
    /// every persistent note currently relevant for that date, minus whatever is already in
    /// <see cref="SelectedOperationalNotes"/> (Phase 11D Part U). Local-only; a failure degrades to
    /// an empty suggestion list rather than surfacing an error, since this is a secondary/advisory
    /// list, not the draft itself. Guarded against a date switch that completed while this call was
    /// in flight (Part Z) exactly like <see cref="AddOperationalNoteAsync"/>.
    /// </summary>
    private async Task RefreshOperationalNoteSuggestionsAsync(DateOnly date)
    {
        IReadOnlyList<OperationalNote> relevant;
        try
        {
            relevant = await _service.GetRelevantOperationalNoteSuggestionsAsync(date).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Failed to load operational note suggestions for {OperatingDate}.", date);
            relevant = [];
        }

        if (date != SelectedDate)
        {
            return;
        }

        var selectedIds = SelectedOperationalNotes.Select(row => row.SourceOperationalNoteId).ToHashSet();
        AvailableOperationalNoteSuggestions = relevant
            .Where(note => !selectedIds.Contains(note.Id))
            .Select(note => new AssociateOperationalNoteSuggestionRowViewModel(
                AssociateOperationalNoteSuggestionPresentation.Build(note, date), AddOperationalNoteAsync))
            .ToList();
    }

    /// <summary>
    /// Opens the single compact Early Ride Time editor (Phase 17D §3), loading both the persisted
    /// monthly record for the selected date's month and any existing date override in one operation
    /// so the Monthly Default and Date Override sections both start pre-filled. Monthly fields are
    /// pre-filled from the <em>persisted monthly record</em>, never from
    /// <see cref="EffectiveEarlyRideTime"/> — that value may currently be coming from a date override,
    /// and editing "the month" must always start from the month's own saved default.
    /// </summary>
    /// <summary>
    /// Shows the effective Early Ride Time of <paramref name="date"/> after an ERT save/remove (spec Part 4/16). Early Ride
    /// Time is not part of the draft (Phase 17B), so only that value of the workspace is replaced: the editable fields,
    /// unsaved edits, their pending autosave and a save failure stay exactly as they are. When the read fails, what was
    /// saved is shown by the next official-data reload instead, like any other newer data (<see cref="ShowWaitingOfficialData"/>).
    /// </summary>
    private async Task RefreshWorkspaceAsync(DateOnly date)
    {
        var request = ++_ertRefreshVersion;
        try
        {
            var workspace = await _service.LoadAssociateDateAsync(date).ConfigureAwait(true);
            if (request == _ertRefreshVersion && date == SelectedDate && Workspace is { } current && current.OperatingDate == date)
            {
                Workspace = current with { EarlyRideTime = workspace.EarlyRideTime };
                _editorVersion++; // a check or reload that read the previous Early Ride Time must not put it back.
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _officialDataReloadDeferred |= date == SelectedDate;
            _logger?.LogWarning(ex, "Failed to show the saved Early Ride Time for {OperatingDate}; it is read again with the next reload.", date);
        }
    }

    /// <summary>
    /// The Early Ride Time panel may have no unsaved text any more (saved, or closed): official data that waited for it is now
    /// shown by the ordinary reload, which still waits while anything else is unsaved.
    /// </summary>
    private void ShowWaitingOfficialData()
    {
        if ((SaveBlockedMessage == DateSwitchBlockedByErtMessage && !EarlyRideTimeEditor.HoldsRefusedText)
            || (SaveBlockedMessage == DateSwitchBlockedByTextMessage && !WouldLoseText(SelectedDate))
            || (SaveBlockedMessage?.StartsWith(CloseBlockedByErtMessage, StringComparison.Ordinal) == true && !EarlyRideTimeEditor.IsDirty)
            || (SaveBlockedMessage?.StartsWith(CloseBlockedByPriceMessage, StringComparison.Ordinal) == true && !PriceEditor.IsDirty))
        {
            SaveBlockedMessage = null; // that text has been saved or discarded.
        }

        if (_officialDataReloadDeferred)
        {
            _pendingOfficialDataReload = HandleOfficialDataChangedAsync(new DataChange(DataChangeKind.OfficialData, SelectedDate));
        }
    }

    partial void OnManualHoursOverrideEnabledChanged(bool value)
    {
        NotifyGateOverrideDependents();
        ScheduleAutosave();
    }

    partial void OnPrivateBuyoutEnabledChanged(bool value)
    {
        NotifyGateOverrideDependents(); // a buyout can turn a Closed date Open, which is when entrance overrides apply.
        ScheduleAutosave();
    }

    partial void OnPrivateBuyoutDetailsChanged(string? value) => ScheduleAutosave();

    /// <summary>
    /// Phase 13E's typable-time commit path, shared by all four Manual Hours/Private Buyout fields
    /// via the delegates below so the actual parsing rule lives in exactly one place
    /// (<see cref="OperationalTimeParser"/>, spec Part G) even though each field still needs its own
    /// backing field/error/notifications. On success: the last-valid committed value updates, the
    /// field is rewritten to its canonical display if it isn't already (Part D/P — harmless no-op
    /// re-entry into the same handler when the text is already normalized), and autosave is scheduled.
    /// On failure: nothing about the committed value changes — an unparseable keystroke can never
    /// become active effective-hours data (Part N) — only the error message updates.
    /// </summary>
    private void CommitOperationalTimeText(
        string? text,
        Action<TimeOnly?> setCommitted,
        Action<string?> setParseError,
        Action<string?> setNormalizedText,
        Action notifyDependents)
    {
        if (!OperationalTimeParser.TryParse(text, out var parsed, out var error))
        {
            setParseError(error);
            return;
        }

        setParseError(null);
        setCommitted(parsed);
        notifyDependents();

        var normalized = parsed is { } time ? OperationalTimeFormatter.Format(time) : null;
        if (!string.Equals(normalized, text, StringComparison.Ordinal))
        {
            setNormalizedText(normalized);
        }

        ScheduleAutosave();
    }

    partial void OnManualOpeningTimeTextChanged(string? value) => CommitOperationalTimeText(
        value,
        setCommitted: v => _manualOpeningTime = v,
        setParseError: e => { _manualOpeningTimeParseError = e; OnPropertyChanged(nameof(ManualOpeningTimeError)); },
        setNormalizedText: t => ManualOpeningTimeText = t,
        notifyDependents: () =>
        {
            OnPropertyChanged(nameof(ManualOpeningTimeError));
            OnPropertyChanged(nameof(ParkHours));
            OnPropertyChanged(nameof(ManualHoursWarningText));
        });

    partial void OnManualClosingTimeTextChanged(string? value) => CommitOperationalTimeText(
        value,
        setCommitted: v => _manualClosingTime = v,
        setParseError: e => { _manualClosingTimeParseError = e; OnPropertyChanged(nameof(ManualClosingTimeError)); },
        setNormalizedText: t => ManualClosingTimeText = t,
        notifyDependents: () =>
        {
            OnPropertyChanged(nameof(ManualClosingTimeError));
            OnPropertyChanged(nameof(ParkHours));
            OnPropertyChanged(nameof(ManualHoursWarningText));
        });

    partial void OnPrivateBuyoutOpeningTimeTextChanged(string? value) => CommitOperationalTimeText(
        value,
        setCommitted: v => _privateBuyoutOpeningTime = v,
        setParseError: e => { _privateBuyoutOpeningTimeParseError = e; OnPropertyChanged(nameof(PrivateBuyoutOpeningTimeError)); },
        setNormalizedText: t => PrivateBuyoutOpeningTimeText = t,
        notifyDependents: () =>
        {
            OnPropertyChanged(nameof(PrivateBuyoutOpeningTimeError));
            OnPropertyChanged(nameof(ParkHours));
            OnPropertyChanged(nameof(PrivateBuyoutHoursWarningText));
        });

    partial void OnPrivateBuyoutClosingTimeTextChanged(string? value) => CommitOperationalTimeText(
        value,
        setCommitted: v => _privateBuyoutClosingTime = v,
        setParseError: e => { _privateBuyoutClosingTimeParseError = e; OnPropertyChanged(nameof(PrivateBuyoutClosingTimeError)); },
        setNormalizedText: t => PrivateBuyoutClosingTimeText = t,
        notifyDependents: () =>
        {
            OnPropertyChanged(nameof(PrivateBuyoutClosingTimeError));
            OnPropertyChanged(nameof(ParkHours));
            OnPropertyChanged(nameof(PrivateBuyoutHoursWarningText));
        });

    partial void OnNorthGateOverrideTextChanged(string? value) => CommitOperationalTimeText(
        value,
        setCommitted: v => _northGateOverride = v,
        setParseError: e => { _northGateOverrideParseError = e; OnPropertyChanged(nameof(NorthGateOverrideError)); },
        setNormalizedText: t => NorthGateOverrideText = t,
        notifyDependents: NotifyGateOverrideDependents);

    partial void OnAvenueOverrideTextChanged(string? value) => CommitOperationalTimeText(
        value,
        setCommitted: v => _avenueOverride = v,
        setParseError: e => { _avenueOverrideParseError = e; OnPropertyChanged(nameof(AvenueOverrideError)); },
        setNormalizedText: t => AvenueOverrideText = t,
        notifyDependents: NotifyGateOverrideDependents);

    private void NotifyGateOverrideDependents()
    {
        OnPropertyChanged(nameof(NorthGateOverrideError));
        OnPropertyChanged(nameof(AvenueOverrideError));
        OnPropertyChanged(nameof(ParkHours));
        OnPropertyChanged(nameof(NorthGateIsOverridden));
        OnPropertyChanged(nameof(AvenueIsOverridden));
        OnPropertyChanged(nameof(CanResetNorthGateOverride));
        OnPropertyChanged(nameof(CanResetAvenueOverride));
    }

    partial void OnProjectedAttendanceTextChanged(string? value)
    {
        if (TryParseNonNegativeInt(value, out var parsed, out var error))
        {
            ProjectedAttendanceError = null;
            _projectedAttendance = parsed;
            if (!_isRegroupingCountText)
            {
                ScheduleAutosave();
            }
        }
        else
        {
            ProjectedAttendanceError = error;
        }
    }

    partial void OnPreSoldsTextChanged(string? value)
    {
        if (TryParseNonNegativeInt(value, out var parsed, out var error))
        {
            PreSoldsError = null;
            _preSolds = parsed;
            if (!_isRegroupingCountText)
            {
                ScheduleAutosave();
            }
        }
        else
        {
            PreSoldsError = error;
        }
    }

    partial void OnOperationalNotesTextChanged(string? value) => ScheduleAutosave();

    partial void OnSelectedDailyFeatureTypeOptionChanged(DailyFeatureTypeOption value) => ScheduleAutosave();

    partial void OnDailyFeatureTextChanged(string? value) => ScheduleAutosave();

    partial void OnIncludeDailyAdmissionChanged(bool value) => ScheduleAutosave();

    partial void OnIncludeFastLaneChanged(bool value) => ScheduleAutosave();

    partial void OnIncludePromotionsChanged(bool value) => ScheduleAutosave();

    partial void OnIncludeSeasonPassesChanged(bool value) => ScheduleAutosave();

    partial void OnIncludeAddOnsChanged(bool value) => ScheduleAutosave();

    partial void OnIncludeHauntedAttractionsChanged(bool value) => ScheduleAutosave();

    partial void OnIncludeOperationalNotesChanged(bool value) => ScheduleAutosave();

    partial void OnIncludeShowsChanged(bool value) => ScheduleAutosave();

    /// <summary>Pushes a freshly loaded/refreshed workspace's draft into the editable fields without treating that as a user edit (see <see cref="_isApplyingWorkspace"/>), then publishes the workspace itself. An entry that is not a valid time or number yet is not in any draft, so a reload of the same date leaves it, with its message.</summary>
    private void ApplyWorkspaceToFields(AssociateWorkspace workspace)
    {
        _isApplyingWorkspace = true;
        _editorVersion++;
        try
        {
            var draft = workspace.Draft;
            var isSameDate = _draftDateInEdit == workspace.OperatingDate;

            ManualHoursOverrideEnabled = draft.ManualHoursOverride.Enabled;
            _manualOpeningTime = draft.ManualHoursOverride.OpeningTime;
            if (!isSameDate || _manualOpeningTimeParseError is null)
            {
                _manualOpeningTimeParseError = null;
                ManualOpeningTimeText = FormatTimeOrNull(draft.ManualHoursOverride.OpeningTime);
            }

            _manualClosingTime = draft.ManualHoursOverride.ClosingTime;
            if (!isSameDate || _manualClosingTimeParseError is null)
            {
                _manualClosingTimeParseError = null;
                ManualClosingTimeText = FormatTimeOrNull(draft.ManualHoursOverride.ClosingTime);
            }

            PrivateBuyoutEnabled = draft.PrivateBuyout.Enabled;
            _privateBuyoutOpeningTime = draft.PrivateBuyout.OpeningTime;
            if (!isSameDate || _privateBuyoutOpeningTimeParseError is null)
            {
                _privateBuyoutOpeningTimeParseError = null;
                PrivateBuyoutOpeningTimeText = FormatTimeOrNull(draft.PrivateBuyout.OpeningTime);
            }

            _privateBuyoutClosingTime = draft.PrivateBuyout.ClosingTime;
            if (!isSameDate || _privateBuyoutClosingTimeParseError is null)
            {
                _privateBuyoutClosingTimeParseError = null;
                PrivateBuyoutClosingTimeText = FormatTimeOrNull(draft.PrivateBuyout.ClosingTime);
            }

            PrivateBuyoutDetails = draft.PrivateBuyout.Details;

            _northGateOverride = draft.NorthGateOpeningOverride;
            if (!isSameDate || _northGateOverrideParseError is null)
            {
                _northGateOverrideParseError = null;
                NorthGateOverrideText = FormatTimeOrNull(draft.NorthGateOpeningOverride);
            }

            _avenueOverride = draft.AvenueOpeningOverride;
            if (!isSameDate || _avenueOverrideParseError is null)
            {
                _avenueOverrideParseError = null;
                AvenueOverrideText = FormatTimeOrNull(draft.AvenueOpeningOverride);
            }

            NotifyGateOverrideDependents();

            _projectedAttendance = draft.ProjectedAttendance;
            if (!isSameDate || ProjectedAttendanceError is null)
            {
                ProjectedAttendanceText = CountEditorTextFor(ProjectedAttendanceText, draft.ProjectedAttendance);
                ProjectedAttendanceError = null;
            }

            _preSolds = draft.PreSolds;
            if (!isSameDate || PreSoldsError is null)
            {
                PreSoldsText = CountEditorTextFor(PreSoldsText, draft.PreSolds);
                PreSoldsError = null;
            }

            // Phase 17B: Early Ride Time is no longer part of the draft — nothing to populate here.
            // The effective-ERT display properties read workspace.EarlyRideTime directly; the
            // compact editor panel (Phase 17D §3, EarlyRideTimeEditorViewModel since Phase 36C) populates itself on demand
            // since it needs the underlying monthly/override records, not the resolved effective value.
            EarlyRideTimeEditor.CloseForWorkspaceReplacement();

            OperationalNotesText = string.Join(Environment.NewLine, draft.OperationalNotes);

            SelectedOperationalNotes = BuildSelectedOperationalNoteRows(workspace);

            SelectedDailyFeatureTypeOption = DailyFeatureTypeOption.For(draft.DailyFeatureType);
            DailyFeatureText = draft.DailyFeatureText;

            IncludeDailyAdmission = draft.SectionSelection.IncludeDailyAdmission;
            IncludeFastLane = draft.SectionSelection.IncludeFastLane;
            IncludePromotions = draft.SectionSelection.IncludePromotions;
            IncludeSeasonPasses = draft.SectionSelection.IncludeSeasonPasses;
            IncludeAddOns = draft.SectionSelection.IncludeAddOns;
            IncludeHauntedAttractions = draft.SectionSelection.IncludeHauntedAttractions;
            IncludeOperationalNotes = draft.SectionSelection.IncludeOperationalNotes;
            IncludeShows = draft.Shows?.IncludeInPassdown ?? false;

            BuildProductSections(workspace);
            BuildShowRows(workspace);
            SeasonContext = SeasonContextPresentation.Build(
                workspace.Season,
                draft.SectionSelection.IncludeHauntedAttractions,
                workspace.Products.Any(product => product.Category == SourceCategory.HauntedAttractions));
            StartDealsLoad();

            _draftDateInEdit = workspace.OperatingDate;
            _draftBaseHash = workspace.DraftContentHash;
            if (_unsettledNoteChange is { } noteChange && noteChange.Date == workspace.OperatingDate)
            {
                _noteChangeMessageSubject = (noteChange.Date, noteChange.NoteId);
                NoteChangeMessage = noteChange.IsIn(draft.SelectedOperationalNotes) ? null : NoteChangeFailedMessage;
            }

            _unsettledNoteChange = null; // the fields now show what is stored.
            _isDirty = false;
            SaveFailureReason = null;
            SaveBlockedMessage = null;
            AutosaveState = AssociateAutosaveState.Saved;
        }
        finally
        {
            _isApplyingWorkspace = false;
        }

        Workspace = workspace;
    }

    /// <summary>
    /// Groups the composed workspace's official products by display section (spec Phase 4D Part B,
    /// revised Phase 15A to resolve through <see cref="ProductDisplaySectionResolver"/> rather than
    /// grouping by raw <see cref="SourceCategory"/> — this is what stops the same real-world product
    /// from showing under two differently-named headings on the Products screen, matching the PDF's
    /// own fix). Pairs each section with its status banner (Phase 4B Part E) when it currently has
    /// zero rows, and rebuilds the custom-product rows from the draft's own
    /// <see cref="AssociateDraftPayload.CustomProducts"/> (never from <see cref="AssociateProduct"/>
    /// projections — that is how <see cref="CustomProductEntry.Notes"/> stays editable, spec Part G,
    /// without forcing a meaningless Notes field onto official products). A category whose resolved
    /// section is <see langword="null"/> (Bring-A-Friend Duo's own dated category, the dated ordinary
    /// Bring-A-Friend category) never contributes a section or a status banner here — both are already
    /// represented by their Promotions catalog counterpart. A section with neither product rows nor a
    /// status entry is not built at all — no fabricated empty section (spec Part B/H).
    /// </summary>
    private void BuildProductSections(AssociateWorkspace workspace)
    {
        var statusBySection = workspace.CategoryStatuses
            .Select(status => (Status: status, Section: ProductDisplaySectionResolver.Resolve(status.Category)))
            .Where(entry => entry.Section is not null)
            .ToDictionary(entry => entry.Section!.Value, entry => entry.Status);

        // Phase 31: an event product whose official season has ended is listed apart, never as current.
        PastSeasonProducts = workspace.Products
            .Where(product => !product.IsCustom && product.IsPastSeason)
            .Select(product => new PastSeasonProductViewModel(
                product.DisplayName,
                product.OfficialDisplayPrice ?? (product.OfficialPriceAmount is { } amount ? amount.ToString("C", PresentationCulture.UnitedStates) : "—"),
                product.PastSeasonNote!))
            .ToList();

        var officialBySection = ProductDisplaySectionResolver.ResolveAll(workspace.Products.Where(product => !product.IsCustom && !product.IsPastSeason))
            .GroupBy(entry => entry.Section, entry => entry.Product)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<AssociateProduct>)group.ToList());

        var sections = officialBySection.Keys.Concat(statusBySection.Keys).Distinct().OrderBy(ProductDisplaySectionResolver.DisplayOrder);

        var result = new List<ProductCategorySectionViewModel>();
        foreach (var section in sections)
        {
            var products = officialBySection.GetValueOrDefault(section, []);
            var status = statusBySection.TryGetValue(section, out var sectionStatus)
                ? CategoryStatusPresentation.Build(sectionStatus, products.Count)
                : null;

            if (products.Count == 0 && status is null)
            {
                continue;
            }

            var sectionName = ProductDisplaySectionDisplay.FriendlyName(section);
            var rows = products.Select(product => new ProductRowViewModel(product, ScheduleAutosave, RequestPriceHistory, OfficialDetails.Open, OpenPriceEditor)).ToList();
            foreach (var row in rows)
            {
                row.SectionName = sectionName;
                row.ApplyImportantDetails(_importantDetailsIndex.Find(row.Product), _externalLinkLauncher);
            }

            var categorySection = new ProductCategorySectionViewModel(
                sectionName, status, rows, PassSourcePresentation.SourceNote(section, products),
                OfficialSourceLinkViewModel.TryCreate(PassSourcePresentation.SourceUrl(section, products), _externalLinkLauncher),
                isExpanded: !_collapsedProductSections.Contains(sectionName),
                expandedChanged: OnProductSectionExpandedChanged);
            categorySection.ApplySearch(ProductSearchText);
            result.Add(categorySection);
        }

        ProductSections = result;
        HistoricalPricingNotice = BuildHistoricalPricingNotice(workspace);

        CustomProducts = new ObservableCollection<CustomProductRowViewModel>(
            workspace.Draft.CustomProducts.Select(custom => new CustomProductRowViewModel(custom, ScheduleAutosave, RemoveCustomProduct, OpenPriceEditor)));
        ApplyProductSearch();
    }

    /// <summary>Phase 21C: rows from the workspace's reconciled Shows section — this date's only.</summary>
    private void BuildShowRows(AssociateWorkspace workspace)
    {
        var section = workspace.Shows;
        if (_expandedShowsDate != workspace.OperatingDate)
        {
            _expandedShowIds.Clear();
            _expandedShowsDate = workspace.OperatingDate;
        }

        ShowRows = section.Rows
            .Select(row => new AssociateShowRowViewModel(row, OnShowSelectionChanged, _expandedShowIds.Contains(row.ShowId), OnShowExpansionChanged))
            .ToList();

        var presentation = ShowSchedulePresentation.Build(section.Schedule, _clock.UtcNow);
        ShowsStatusText = ShowRows.Count == 0 ? presentation.StatusText : null;
        ShowsFreshnessText = presentation.FreshnessText;
        var dateText = AssociateDateNavigationPresentation.Build(workspace.OperatingDate, EasternToday).DateText;
        ShowsSubtitleText = presentation.FreshnessText is { } freshness ? $"{dateText} · {freshness}" : dateText;
    }

    internal static string? BuildHistoricalPricingNotice(AssociateWorkspace workspace) =>
        workspace.PricingTimeframe != AssociatePricingTimeframe.Historical
            ? null
            : workspace.IsHistoricalPricingUnavailable
                ? HistoricalPricingPolicy.UnavailableMessage
                : $"Showing prices recorded for {workspace.OperatingDate.ToString("MMMM d, yyyy", PresentationCulture.UnitedStates)}. Current catalog products are not shown for past dates.";

    /// <summary>Converts the current editable fields into a full <see cref="AssociateDraftPayload"/>, including product overrides/custom products read from the current <see cref="ProductSections"/>/<see cref="CustomProducts"/> row view models (spec Phase 4D Parts D/E/F).</summary>
    private AssociateDraftPayload BuildDraft()
    {
        var existing = Workspace?.Draft ?? AssociateDraftPayload.CreateDefault();

        var productOverrides = ProductSections
            .SelectMany(section => section.Products)
            .ToDictionary(row => row.ProductIdentity, row => new ProductDraftOverride(row.IncludeOnPdf, row.DisplayPriceOverride));

        // Phase 31: a past-season product is not an editable row, but its saved choice is kept exactly
        // as it was (so it applies again if an official check re-lists the product).
        foreach (var product in Workspace?.Products.Where(product => product.IsPastSeason) ?? [])
        {
            if (!productOverrides.ContainsKey(product.ProductIdentity) &&
                existing.ProductOverrides.TryGetValue(product.ProductIdentity, out var saved))
            {
                productOverrides[product.ProductIdentity] = saved;
            }
        }

        return existing with
        {
            ManualHoursOverride = new ManualHoursOverride(ManualHoursOverrideEnabled, _manualOpeningTime, _manualClosingTime),
            PrivateBuyout = new PrivateBuyoutOverride(PrivateBuyoutEnabled, _privateBuyoutOpeningTime, _privateBuyoutClosingTime, NullIfBlank(PrivateBuyoutDetails)),
            NorthGateOpeningOverride = _northGateOverride,
            AvenueOpeningOverride = _avenueOverride,
            ProjectedAttendance = _projectedAttendance,
            PreSolds = _preSolds,
            OperationalNotes = ParseLines(OperationalNotesText),
            DailyFeatureType = SelectedDailyFeatureTypeOption.Value,
            DailyFeatureText = NullIfBlank(DailyFeatureText),
            ProductOverrides = productOverrides,
            CustomProducts = CustomProducts.Select(row => row.ToEntry()).ToList(),
            SectionSelection = new PassdownSectionSelection(
                IncludeDailyAdmission,
                IncludeFastLane,
                IncludePromotions,
                IncludeSeasonPasses,
                IncludeAddOns,
                IncludeOperationalNotes,
                IncludeHauntedAttractions),
            Shows = AssociateShowsSection.BuildSelection(
                IncludeShows,
                ShowRows.Where(row => row.IsSelected).Select(row => row.Row),
                existing.Shows,
                _clock.UtcNow),
        };
    }

    /// <summary>
    /// Any edit marks the draft unsaved and (re)starts the debounce timer (spec §8.3's "short
    /// debounce"); a later edit before the timer elapses cancels and replaces it rather than
    /// queuing a second save, so rapid typing never produces one save per keystroke. No-ops while
    /// <see cref="ApplyWorkspaceToFields"/> is itself assigning the fields — that is a data load,
    /// not a user edit.
    /// </summary>
    private void ScheduleAutosave()
    {
        if (_isApplyingWorkspace)
        {
            return;
        }

        // Phase 33: every editor change funnels through here — the preview schedules its own refresh
        // (Phase 34B-1: leading edge + trailing quiet window). Autosave below never waits on the preview.
        Preview.NotifyContentChanged();
        RefreshPassdownInclusion(); // Phase 42A: switches, show selection, product includes and prices.

        _isDirty = true;
        _editorVersion++;
        if (AutosaveState != AssociateAutosaveState.SaveFailed)
        {
            AutosaveState = AssociateAutosaveState.Unsaved; // Phase 23: a failure stays visible until a save succeeds.
        }

        if (_draftDateInEdit is not { } date)
        {
            return; // nothing loaded yet to attach this edit to.
        }

        _debounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _debounceCts = cts;
        _pendingAutosave = RunAutosaveAsync(date, cts.Token);
    }

    private async Task RunAutosaveAsync(DateOnly date, CancellationToken debounceToken)
    {
        try
        {
            await _autosaveDelay(_autosaveDebounce, debounceToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return; // superseded by a newer edit or a flush-then-switch.
        }

        if (debounceToken.IsCancellationRequested)
        {
            return;
        }

        await SaveDraftNowAsync(date).ConfigureAwait(true);
    }

    /// <summary>
    /// The one place <see cref="IAssociatePassdownService.SaveDraftAsync"/> is actually called.
    /// Serialized by <see cref="_saveSemaphore"/> so overlapping calls (a debounce firing while a
    /// flush is already saving, or vice versa) can never race — a second caller simply waits, then
    /// saves whatever the editable fields hold at that later point, never a stale snapshot.
    /// </summary>
    /// <remarks>
    /// Phase 23A: returns whether this attempt persisted. A failure leaves the edits dirty and on screen
    /// and is reported once — the caller decides whether anything is retried; this method never retries.
    /// </remarks>
    private async Task<bool> SaveDraftNowAsync(DateOnly date)
    {
        await _saveSemaphore.WaitAsync().ConfigureAwait(true);
        if (_draftDateInEdit != date)
        {
            _saveSemaphore.Release();
            return true; // the fields now belong to another date; only that date may be saved from them.
        }

        var settlesNoteChange = _unsettledNoteChange is not null;
        if (settlesNoteChange && !_isDirty)
        {
            _saveSemaphore.Release();
            return true; // nothing to save, and what is stored is not known.
        }

        _saveInFlight = true;
        var saveFailed = false;
        try
        {
            AutosaveState = AssociateAutosaveState.Saving;
            await SettleNoteChangeAsync().ConfigureAwait(true); // fails this save when what is stored cannot be read.
            _isDirty = false;
            var draft = BuildDraft();

            // Phase 18B REL-004: conditional on the version this editor loaded/last saved — a draft that
            // Personal Sync changed underneath it becomes an explicit conflict, never an overwrite.
            var saveResult = await _service.SaveEditorDraftAsync(date, draft, _draftBaseHash).ConfigureAwait(true);
            var status = saveResult.Status;
            if (_draftDateInEdit == date)
            {
                _draftBaseHash = saveResult.ContentHash;
            }

            if (_conflictBlocksSaving)
            {
                (SyncConflictMessage, _conflictBlocksSaving) = (null, false);
            }

            if (saveResult.ConflictDetected)
            {
                SyncConflictMessage = DraftSyncConflictMessage;
            }

            if (Workspace is { } current && current.OperatingDate == date)
            {
                // Phase 33: the preview was already built from these edits (draft applied in memory) — a save
                // changes no PDF content, so it does not trigger a regeneration.
                _suppressPreviewNotification = true;
                try
                {
                    Workspace = WithDraftApplied(current, draft) with { SaveStatus = status, DraftContentHash = saveResult.ContentHash };
                }
                finally
                {
                    _suppressPreviewNotification = false;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Failed to autosave the Associate draft for {OperatingDate}.", date);
            _isDirty = true; // the edit is still only local; a later edit, Retry Save, or flush tries again (once).
            saveFailed = true;
            SaveFailureReason = ex.Message;
            if (ex is UndecidedConflictException)
            {
                (SyncConflictMessage, _conflictBlocksSaving) = (ex.Message, true);
            }
        }
        finally
        {
            _saveInFlight = false;
            if (!saveFailed)
            {
                SaveFailureReason = null;
                SaveBlockedMessage = null;
            }

            AutosaveState = saveFailed ? AssociateAutosaveState.SaveFailed
                : _isDirty ? AssociateAutosaveState.Unsaved
                : AssociateAutosaveState.Saved;
            _saveSemaphore.Release();
        }

        // Phase 19A: newer official data arrived while this editor had unsaved edits; now that they are
        // saved (and nothing new was typed meanwhile), show it.
        if (_officialDataReloadDeferred && !_isDirty && _draftDateInEdit == date && date == SelectedDate && !IsCheckingOnline)
        {
            _pendingOfficialDataReload = HandleOfficialDataChangedAsync(new DataChange(DataChangeKind.OfficialData, date));
        }

        if (settlesNoteChange && _unsettledNoteChange is null && date == SelectedDate)
        {
            await RefreshOperationalNoteSuggestionsAsync(date).ConfigureAwait(true);
        }

        return !saveFailed;
    }

    /// <summary>
    /// <paramref name="current"/> with <paramref name="draft"/> applied the way the PDF reads it: the
    /// draft itself, park hours recomputed from its manual/buyout/gate overrides, and its per-product
    /// include/price overrides reflected onto <see cref="AssociateWorkspace.Products"/>. Pure — used by
    /// <see cref="SaveDraftNowAsync"/> after a save and (Phase 18F) by <see cref="CopyForTeamsAsync"/>
    /// to see unsaved edits without saving them.
    /// </summary>
    private static AssociateWorkspace WithDraftApplied(AssociateWorkspace current, AssociateDraftPayload draft)
    {
        // The draft's manual/buyout override must be reflected in the workspace's
        // own ParkHours immediately, not only in the live ParkHours getter above — CreatePdfAsync
        // (and anything else reading Workspace directly) builds from this field, and until the
        // next full load/Check Online it would otherwise still show the pre-edit hours.
        var parkHours = RecomputeParkHours(
            current.ParkHours,
            draft.ManualHoursOverride.Enabled, draft.ManualHoursOverride.OpeningTime, draft.ManualHoursOverride.ClosingTime,
            draft.PrivateBuyout.Enabled, draft.PrivateBuyout.OpeningTime, draft.PrivateBuyout.ClosingTime,
            draft.NorthGateOpeningOverride, draft.AvenueOpeningOverride);

        // Phase 13D Part AC/AD: the draft's per-product include/price overrides must
        // also be reflected onto Workspace.Products immediately — this is what
        // AssociatePassdownDocumentModelBuilder actually reads (via AssociateProduct.EffectiveDisplayPrice/
        // IncludeOnPdf), not Draft.ProductOverrides directly. Before this fix, CreatePdfAsync's
        // FlushPendingAutosaveAsync -> SaveDraftNowAsync path updated Draft (so the override
        // survived a reload) but left Products holding whatever official/default values the last
        // full compose (initial load / date switch / Check Online) produced, so a custom value
        // typed and saved just before "Create PDF" never reached the PDF unless something else
        // happened to force a full recompose in between. Applies to every official product
        // (dated or catalog) uniformly — never special-cased by category/name.
        var updatedProducts = current.Products
            .Select(product =>
            {
                if (product.IsCustom)
                {
                    return product;
                }

                var productOverride = draft.ProductOverrides.GetValueOrDefault(product.ProductIdentity, ProductDraftOverride.Default);
                return product with
                {
                    IncludeOnPdf = productOverride.IncludeOnPdf,
                    DisplayPriceOverride = productOverride.DisplayPriceOverride,
                };
            })
            .ToList();

        return current with { Draft = draft, ParkHours = parkHours, Products = updatedProducts };
    }

    /// <summary>
    /// Synchronously drains any pending debounce/save for the date currently being edited (spec
    /// Part H/I) before the caller replaces it — a date switch or a Check Online recompose. Cancels
    /// the debounce timer itself (no need to wait 800ms for something about to be flushed anyway)
    /// and saves directly instead.
    ///
    /// Phase 15D: also called from App.axaml.cs's shutdown handler, so an edit made shortly before
    /// the window closes is never silently lost waiting on the 800ms debounce — internal (not
    /// private) purely for that cross-class call within this assembly.
    ///
    /// Phase 23A: returns true only when nothing on screen is left unsaved. The pre-23A version looped
    /// <c>while (_isDirty || _saveInFlight)</c>; a failed save leaves the edit dirty, and SQLite fails
    /// synchronously, so one persistent failure turned any flush (date change, Check Online, a note
    /// change, PDF, close) into an endless synchronous save loop on the UI thread — the RC.1–RC.7
    /// freeze. Now a failed attempt ends the flush at once (one attempt per flush, never a loop), and
    /// the pass count is capped even when every pass succeeds but the associate keeps typing.
    /// </summary>
    internal async Task<bool> FlushPendingAutosaveAsync()
    {
        _debounceCts?.Cancel();

        if (_draftDateInEdit is not { } date)
        {
            return true; // nothing loaded to attach edits to (a failed load clears the editor).
        }

        for (var pass = 0; _isDirty || _saveInFlight; pass++)
        {
            if (pass >= MaxFlushSavePasses || !await SaveDraftNowAsync(date).ConfigureAwait(true))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Phase 23A: the explicit "Retry Save" action shown beside "Save failed — changes not saved". One
    /// attempt per press (the button is disabled while that attempt runs), saving whatever is on screen
    /// now; the failure, and anything it blocked, clears only once the write is confirmed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRetrySave))]
    private async Task RetrySaveAsync()
    {
        _debounceCts?.Cancel();
        if (_draftDateInEdit is { } date)
        {
            await SaveDraftNowAsync(date).ConfigureAwait(true);
        }
    }

    private bool CanRetrySave() => AutosaveState == AssociateAutosaveState.SaveFailed;

    /// <summary>Phase 23A: shown once when closing could not save the edits on screen (see <c>App.AttachShutdownFlush</c>).</summary>
    internal void ShowCloseBlockedBySaveFailure(string? more = null) =>
        SaveBlockedMessage = (IsSaveFailed || HasUnsavedEdits ? CloseBlockedMessage
            : RejectedText is not null ? CloseBlockedByRejectedEntryMessage
            : PriceEditor.IsDirty ? CloseBlockedByPriceMessage
            : EarlyRideTimeEditor.IsDirty ? CloseBlockedByErtMessage
            : CloseBlockedMessage) + more;

    /// <summary>
    /// Phase 22D: when a count field loses focus, shows its valid value with thousands separators
    /// ("38500" → "38,500"). Never runs while typing (no caret jumps), leaves invalid text untouched
    /// so its error stays visible, and is display-only: the parsed value is unchanged, so no autosave
    /// is scheduled and nothing stored differs.
    /// </summary>
    public void RegroupCountFields()
    {
        _isRegroupingCountText = true;
        try
        {
            if (ProjectedAttendanceError is null && FormatCountForEditor(_projectedAttendance) is var attendance && ProjectedAttendanceText != attendance)
            {
                ProjectedAttendanceText = attendance;
            }

            if (PreSoldsError is null && FormatCountForEditor(_preSolds) is var preSolds && PreSoldsText != preSolds)
            {
                PreSoldsText = preSolds;
            }
        }
        finally
        {
            _isRegroupingCountText = false;
        }
    }

    /// <summary>
    /// The text a count field shows after a (re)load: the grouped value — except when the field already
    /// holds that same number (e.g. an official-data reload right after the associate's own autosave),
    /// where the text is left exactly as typed so a focused editor's caret never jumps.
    /// </summary>
    private static string? CountEditorTextFor(string? currentText, int? value) =>
        currentText is not null && TryParseNonNegativeInt(currentText, out var current, out _) && current == value
            ? currentText
            : FormatCountForEditor(value);

    /// <summary>A count field's display text: grouped, or empty when nothing was entered (never "0").</summary>
    private static string? FormatCountForEditor(int? count) => count is { } value ? OperationalCount.Format(value) : null;

    private static bool TryParseNonNegativeInt(string? text, out int? value, out string? error)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = null;
            error = null;
            return true;
        }

        if (!OperationalCount.TryParseEntry(text, out var parsed))
        {
            value = null;
            error = "Enter a whole number.";
            return false;
        }

        if (parsed < 0)
        {
            value = null;
            error = "Enter a number 0 or greater.";
            return false;
        }

        value = parsed;
        error = null;
        return true;
    }

    private static string? NullIfBlank(string? value) => EditorText.NullIfBlank(value);

    private static IReadOnlyList<string> ParseLines(string? text) => EditorText.ParseLines(text);

    private static string? FormatTimeOrNull(TimeOnly? value) => value is { } time ? OperationalTimeFormatter.Format(time) : null;

    /// <summary>Default <see cref="IErtConfigurationService"/> when none is supplied — only reachable if the composition root failed to register the real one; every production path registers <see cref="Application.Ert.ErtConfigurationService"/>. Reads return "nothing configured" rather than throwing (so the effective-ERT display still renders NotConfigured correctly); only a Save/Remove attempt throws.</summary>
    private sealed class UnavailableErtConfigurationService : IErtConfigurationService
    {
        public Task<MonthlyErtConfiguration?> GetMonthlyAsync(int year, int month, CancellationToken cancellationToken = default) =>
            Task.FromResult<MonthlyErtConfiguration?>(null);

        public Task<MonthlyErtConfiguration> SaveMonthlyAsync(MonthlyErtDraft draft, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Early Ride Time configuration is not available.");

        public Task<ErtDateOverride?> GetOverrideAsync(DateOnly operatingDate, CancellationToken cancellationToken = default) =>
            Task.FromResult<ErtDateOverride?>(null);

        public Task<ErtDateOverride> SaveOverrideAsync(ErtDateOverrideDraft draft, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Early Ride Time configuration is not available.");

        public Task RemoveOverrideAsync(DateOnly operatingDate, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Early Ride Time configuration is not available.");

        public Task<ErtEditorSaveResult> SaveMonthlyFromEditorAsync(MonthlyErtDraft draft, string? expectedContentHash, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Early Ride Time configuration is not available.");

        public Task<ErtEditorSaveResult> SaveOverrideFromEditorAsync(ErtDateOverrideDraft draft, string? expectedContentHash, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Early Ride Time configuration is not available.");

        public Task<ErtEditorSaveResult> RemoveOverrideFromEditorAsync(DateOnly operatingDate, string? expectedContentHash, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Early Ride Time configuration is not available.");
    }

    /// <summary>Default <see cref="IPdfSaveFilePicker"/> when none is supplied — only reachable if the composition root failed to register the real one; every production path registers <see cref="Services.AvaloniaPdfSaveFilePicker"/>.</summary>
    private sealed class UnavailablePdfSaveFilePicker : IPdfSaveFilePicker
    {
        public Task<PdfSaveResult> SaveAsync(byte[] pdfBytes, string suggestedFileName, CancellationToken cancellationToken = default) =>
            Task.FromResult(PdfSaveResult.Failed("PDF export is not available."));
    }

    /// <summary>Default <see cref="IClipboardService"/> when none is supplied — only reachable if the composition root failed to register the real one; every production path registers <see cref="Services.AvaloniaClipboardService"/>.</summary>
    private sealed class UnavailableClipboardService : IClipboardService
    {
        public Task SetTextAsync(string text, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Clipboard is not available.");
    }
}
