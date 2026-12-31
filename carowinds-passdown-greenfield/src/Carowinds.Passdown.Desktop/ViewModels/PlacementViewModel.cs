using System.Collections.ObjectModel;
using System.Globalization;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Documents.Placement;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 40 (spec §24A; redesign approved 2026-12-10, refined in Phase 40C): the Admissions Placement section. Day (the default), Week and Overview
/// views over any past, today or future date. It never changes the Passdown date, retrieves online data or saves the
/// passdown draft. Edits save on this computer through <see cref="IPlacementStore"/> after a short pause and are flushed
/// before changing date, view or section and at shutdown. Park hours come from saved official data only (a month at a
/// time). Names are never logged.
/// </summary>
public sealed partial class PlacementViewModel : ObservableObject
{
    internal static readonly TimeSpan DefaultSaveDebounce = TimeSpan.FromMilliseconds(500);
    internal static readonly TimeSpan DefaultPreviewDebounce = TimeSpan.FromMilliseconds(250);

    private static readonly CultureInfo UnitedStates = CultureInfo.GetCultureInfo("en-US");

    private readonly IPlacementStore _store;
    private readonly IPlacementImageCopier? _imageCopier;
    private readonly IPlacementWorkbookReader? _workbookReader;
    private readonly IPlacementWorkbookPicker? _workbookPicker;
    private readonly Func<DateOnly, Task<IReadOnlyDictionary<DateOnly, PlacementParkDay>>> _monthHours;
    private readonly Func<DateOnly> _today;
    private readonly ILogger? _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<PlacementTable, byte[]> _renderPng;
    private readonly Dictionary<DateOnly, IReadOnlyDictionary<DateOnly, PlacementParkDay>> _hoursByMonth = [];
    private readonly List<PlacementDayEditor> _editors = [];

    private readonly IPlacementRulesStore? _rulesStore;
    private readonly IPlacementDisplayPreferenceStore? _displayStore;
    private readonly Func<DateTimeOffset> _now;

    private IReadOnlyList<PlacementLocation> _locations = PlacementDefaults.Locations;
    private PlacementRuleSet _rules = PlacementRuleSet.Defaults;
    private bool _rulesReadable = true;
    private bool _rulesChangeable = true;
    private bool _activated;
    private int _loadGeneration;
    private int _previewGeneration;
    private CancellationTokenSource? _pendingSaveDelay;
    private int _editVersion;
    private string? _unsavedReason;
    private bool _isCloseWarning;
    private CancellationTokenSource? _pendingPreviewDelay;
    private string? _importPath;
    private PlacementWorkbookReadResult? _importResult;

    public PlacementViewModel(
        IPlacementStore store,
        IPlacementImageCopier? imageCopier,
        IPlacementWorkbookReader? workbookReader,
        IPlacementWorkbookPicker? workbookPicker,
        Func<DateOnly, Task<IReadOnlyDictionary<DateOnly, PlacementParkDay>>>? monthHours,
        Func<DateOnly> today,
        ILogger? logger = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<PlacementTable, byte[]>? renderPng = null,
        IPlacementRulesStore? rulesStore = null,
        IPlacementDisplayPreferenceStore? displayStore = null,
        Func<DateTimeOffset>? now = null,
        AdmissionsRosterState? roster = null,
        IPlacementRecoveryStore? recovery = null,
        IPlacementRestoreRecovery? restore = null,
        PlacementOpenEntries? openEntries = null)
    {
        _openEntries = openEntries;
        _recovery = recovery;
        _restore = restore;
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _imageCopier = imageCopier;
        _workbookReader = workbookReader;
        _workbookPicker = workbookPicker;
        _monthHours = monthHours ?? (_ => Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(new Dictionary<DateOnly, PlacementParkDay>()));
        _today = today ?? throw new ArgumentNullException(nameof(today));
        _logger = logger;
        _delay = delay ?? Task.Delay;
        _renderPng = renderPng ?? PlacementImageRenderer.RenderPng;
        _rulesStore = rulesStore;
        _displayStore = displayStore;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        Date = _today();
        // Phase 40D: the shared roster (read once, kept in memory) decides suggestions and who may be placed at Admissions One.
        _roster = roster;
        Names = new PlacementNameContext(enforced: roster is not null, _today());
        if (roster is not null)
        {
            roster.Changed += (_, _) => RefreshNames();
        }

        RosterPanel.EditRosterRequested += async (_, _) =>
        {
            // Like Edit hours in Passdown: save this section's entries first; a held entry keeps the user here.
            if (await FlushAsync().ConfigureAwait(true))
            {
                EditRosterRequested?.Invoke(this, EventArgs.Empty);
            }
        };

        Overview = new PlacementOverviewViewModel(HoursAsync, date => SwitchAsync(PlacementViewMode.Day, date), _today);
        Insights = new PlacementInsightsViewModel(date => SwitchAsync(PlacementViewMode.Day, date), _today);
    }

    private readonly AdmissionsRosterState? _roster;

    /// <summary>Phase 40D: roster, suggestions and the Admissions One rule, shared by every date's editor.</summary>
    internal PlacementNameContext Names { get; }

    /// <summary>Phase 40D: the roster for copies, or null where no roster is available (no checks).</summary>
    private AdmissionsRoster? CopyRoster => Names.IsEnforced ? Names.Roster : null;

    private void RefreshNames()
    {
        Names.Update(_roster?.Current, KnownNames);
        foreach (var editor in _editors)
        {
            editor.RefreshNames();
        }

        RefreshRosterPanel();
        if (IsInsightsMode && _insightsSaved is { } saved)
        {
            ShowInsights(saved); // who is on the roster decides who is counted
        }
    }

    // ----- Phase 40D: roster panel (Day view, R9) -----

    /// <summary>Who on the roster is placed on the Day view's date. Filled only while it is shown.</summary>
    public PlacementRosterPanelViewModel RosterPanel { get; } = new();

    /// <summary>Asks the shell to open Settings → Admissions Roster (after this section has saved).</summary>
    public event EventHandler? EditRosterRequested;

    /// <summary>The panel can be offered: a roster exists (the app always has one; tests and fixtures may not).</summary>
    public bool HasRosterPanel => _roster is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRosterPanelShown), nameof(RosterPanelToggleText))]
    public partial bool IsRosterPanelVisible { get; private set; }

    /// <summary>RC.19 Stage 7: the panel lies over the table because the window is small. There it opens only on request and that isn't saved.</summary>
    private bool _isRosterPanelOverlay;
    private bool _isRosterOverlayOpen;

    private bool IsRosterPanelWanted => _isRosterPanelOverlay ? _isRosterOverlayOpen : IsRosterPanelVisible;

    public bool IsRosterPanelShown => IsRosterPanelWanted && IsDayEditing && HasRosterPanel;

    /// <summary>Set by the view when its width changes. The saved choice is for the panel beside the table and stays as it is.</summary>
    internal void SetRosterPanelOverlay(bool isOverlay)
    {
        if (_isRosterPanelOverlay == isOverlay)
        {
            return;
        }

        (_isRosterPanelOverlay, _isRosterOverlayOpen) = (isOverlay, false);
        RosterPanelShownChanged();
    }

    private void RosterPanelShownChanged()
    {
        OnPropertyChanged(nameof(IsRosterPanelShown));
        OnPropertyChanged(nameof(RosterPanelToggleText));
        RefreshRosterPanel();
    }

    public string RosterPanelToggleText => IsRosterPanelWanted ? "Hide roster panel" : "Show roster panel";

    /// <summary>
    /// Phase 40D polish: the panel belongs to Day view only, so its command is offered there only (Week needs the width;
    /// Overview has no date). Week cells keep their roster suggestions and the Admissions One rule either way, and the
    /// Day preference is kept untouched while another view is shown.
    /// </summary>
    public bool IsRosterPanelCommandAvailable => HasRosterPanel && IsDayEditing;

    [RelayCommand]
    private async Task ToggleRosterPanelAsync()
    {
        if (!IsRosterPanelCommandAvailable)
        {
            return;
        }

        if (_isRosterPanelOverlay)
        {
            _isRosterOverlayOpen = !_isRosterOverlayOpen;
            RosterPanelShownChanged();
            return;
        }

        IsRosterPanelVisible = !IsRosterPanelVisible;
        RefreshRosterPanel();
        await SaveDisplayPreferencesAsync().ConfigureAwait(true);
    }

    private void RefreshRosterPanel()
    {
        RosterPanel.Show(IsRosterPanelShown && DayEditor is { } editor && Names.Roster is { } roster
            ? PlacementRosterStatus.For(roster, editor.CurrentDay(), LocationName)
            : null);
    }

    private async Task SaveDisplayPreferencesAsync()
    {
        if (_displayStore is null)
        {
            return;
        }

        try
        {
            await _displayStore.SaveAsync(new PlacementDisplayPreferences(IsPreviewVisible, IsRosterPanelVisible)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning("Placement display preference could not be saved ({ExceptionType}).", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Phase 40D: the narrowest readable date in Week view — two subcolumns, Open and Close, of at least
    /// <see cref="WeekMinShiftWidth"/> each. Below this the grid scrolls sideways.
    /// </summary>
    public static double WeekMinColumnWidth => 2 * WeekMinShiftWidth;

    public static double WeekMinShiftWidth => 100;

    /// <summary>Phase 40D: the roster panel's width; below <see cref="RosterPanelOverlayBelow"/> section width it overlays the table.</summary>
    public static double RosterPanelWidth => 290;

    /// <summary>RC.19 Stage 7: the panel's widest, and the Day table's, on a large window.</summary>
    public static double RosterPanelMaxWidth => 480;

    public static double DayTableMaxWidth => 1080;

    public static double RosterPanelOverlayBelow => 1000;

    /// <summary>Phase 40D: the date header (date and hours over "Open | Close"), shared by the pinned "Location" corner.</summary>
    public static double WeekHeaderHeight => 62;

    /// <summary>Phase 40D: the "Breaker / Float" section line, shared by the pinned column and the grid.</summary>
    public static double WeekSectionHeight => 30;

    public static IReadOnlyList<string> WeekdayHeaders { get; } = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    // ----- View and date -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDayMode), nameof(IsWeekMode), nameof(IsOverviewMode), nameof(IsInsightsMode), nameof(HasPeriodNavigation), nameof(PeriodText), nameof(PeriodBadgeText), nameof(HasPeriodBadge), nameof(TodayLabel),
        nameof(PreviousLabel), nameof(NextLabel), nameof(IsDayEditing), nameof(IsWeekEditing), nameof(IsOverviewShown), nameof(IsInsightsShown), nameof(IsDayPreviewShown), nameof(IsRosterPanelShown), nameof(IsRosterPanelCommandAvailable))]
    public partial PlacementViewMode Mode { get; private set; } = PlacementViewMode.Day;

    public bool IsDayMode => Mode == PlacementViewMode.Day;

    public bool IsWeekMode => Mode == PlacementViewMode.Week;

    public bool IsOverviewMode => Mode == PlacementViewMode.Overview;

    public bool IsInsightsMode => Mode == PlacementViewMode.Insights;

    /// <summary>Insights chooses its own period; the others step through days, weeks or months.</summary>
    public bool HasPeriodNavigation => !IsInsightsMode;

    public bool IsDayEditing => IsDayMode && IsEditingPlacement;

    public bool IsWeekEditing => IsWeekMode && IsEditingPlacement;

    public bool IsOverviewShown => IsOverviewMode && IsEditingPlacement;

    public bool IsInsightsShown => IsInsightsMode && IsEditingPlacement;

    /// <summary>The date the view is anchored on: the day, a date in the week, or a date in the month.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodText), nameof(PeriodBadgeText), nameof(HasPeriodBadge))]
    public partial DateOnly Date { get; private set; }

    public DateOnly WeekStart => MondayOf(Date);

    /// <summary>"Thursday, December 10, 2026", "Dec 7 – 13, 2026" or "December 2026".</summary>
    public string PeriodText => Mode switch
    {
        PlacementViewMode.Day => Date.ToString("dddd, MMMM d, yyyy", UnitedStates),
        PlacementViewMode.Overview => Date.ToString("MMMM yyyy", UnitedStates),
        _ => WeekText(WeekStart),
    };

    /// <summary>Where the shown period sits relative to today, in words (never colour alone).</summary>
    public string PeriodBadgeText
    {
        get
        {
            var today = _today();
            return Mode switch
            {
                PlacementViewMode.Day => (Date.DayNumber - today.DayNumber) switch
                {
                    0 => "Today",
                    1 => "Tomorrow",
                    -1 => "Yesterday",
                    > 1 => "Planned ahead",
                    _ => "Past date",
                },
                PlacementViewMode.Overview => ((Date.Year * 12) + Date.Month - ((today.Year * 12) + today.Month)) switch
                {
                    0 => "This month",
                    1 => "Next month",
                    > 1 => "Planned ahead",
                    _ => "Past month",
                },
                _ => ((WeekStart.DayNumber - MondayOf(today).DayNumber) / 7) switch
                {
                    0 => "This week",
                    1 => "Next week",
                    -1 => "Last week",
                    > 1 => "Planned ahead",
                    _ => "Past week",
                },
            };
        }
    }

    /// <summary>The period badge, left out when it would only repeat the jump button (Today / This week / This month).</summary>
    public bool HasPeriodBadge => HasPeriodNavigation && !string.Equals(PeriodBadgeText, TodayLabel, StringComparison.Ordinal);

    public string TodayLabel => Mode switch
    {
        PlacementViewMode.Day => "Today",
        PlacementViewMode.Overview => "This month",
        _ => "This week",
    };

    public string PreviousLabel => Mode switch
    {
        PlacementViewMode.Day => "Previous day",
        PlacementViewMode.Overview => "Previous month",
        _ => "Previous week",
    };

    public string NextLabel => Mode switch
    {
        PlacementViewMode.Day => "Next day",
        PlacementViewMode.Overview => "Next month",
        _ => "Next week",
    };

    /// <summary>Names used before on this computer, for suggestions while typing.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> KnownNames { get; private set; } = [];

    // ----- Day view -----

    /// <summary>The date being edited in Day view (null in Week view and Overview).</summary>
    [ObservableProperty]
    public partial PlacementDayEditor? DayEditor { get; private set; }

    [ObservableProperty]
    public partial string HoursText { get; private set; } = "Hours not checked yet";

    /// <summary>"Avenue 3:15 PM · North Gate 3:30 PM" when known (Day view).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGateText))]
    public partial string? GateText { get; private set; }

    public bool HasGateText => !string.IsNullOrEmpty(GateText);

    [ObservableProperty]
    public partial bool IsParkClosed { get; private set; }

    /// <summary>The picture Copy Picture will place on the clipboard (null while the date has no names).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview), nameof(ShowEmptyPreview))]
    public partial byte[]? PreviewPng { get; private set; }

    public bool HasPreview => PreviewPng is not null;

    public bool ShowEmptyPreview => PreviewPng is null;

    /// <summary>
    /// Phase 40C (spec §24A.13): the picture preview beside the Day editor — hidden by default, remembered on this
    /// computer. Copy Picture works either way; the picture is only drawn for the preview while it is shown.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDayPreviewShown), nameof(PreviewToggleText))]
    public partial bool IsPreviewVisible { get; private set; }

    public bool IsDayPreviewShown => IsPreviewVisible && IsDayEditing;

    public string PreviewToggleText => IsPreviewVisible ? "Hide picture preview" : "Show picture preview";

    [RelayCommand]
    private async Task TogglePreviewAsync()
    {
        IsPreviewVisible = !IsPreviewVisible;
        SchedulePreview(immediate: true);
        await SaveDisplayPreferencesAsync().ConfigureAwait(true);
    }

    private async Task LoadDisplayPreferencesAsync()
    {
        if (_displayStore is not null)
        {
            var preferences = await _displayStore.LoadAsync().ConfigureAwait(true);
            IsPreviewVisible = preferences.IsPreviewVisible;
            IsRosterPanelVisible = preferences.IsRosterPanelVisible;
        }
    }

    /// <summary>Phase 40C (spec §24A.13): All / Assigned / Unassigned / Closed. A row stays until the filter or date changes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll), nameof(IsFilterAssigned), nameof(IsFilterUnassigned), nameof(IsFilterClosed))]
    public partial PlacementDayFilter Filter { get; private set; }

    public bool IsFilterAll => Filter == PlacementDayFilter.All;

    public bool IsFilterAssigned => Filter == PlacementDayFilter.Assigned;

    public bool IsFilterUnassigned => Filter == PlacementDayFilter.Unassigned;

    public bool IsFilterClosed => Filter == PlacementDayFilter.Closed;

    [ObservableProperty]
    public partial bool HasNoFilteredRows { get; private set; }

    /// <summary>"4 assigned · 1 closed · 3 open by rule" (Day view).</summary>
    [ObservableProperty]
    public partial string? DaySummaryText { get; private set; }

    [RelayCommand]
    private void SetFilter(PlacementDayFilter filter)
    {
        Filter = filter;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (DayEditor is not { } editor)
        {
            HasNoFilteredRows = false;
            return;
        }

        foreach (var row in editor.Rows)
        {
            row.IsShown = Filter == PlacementDayFilter.All || row.Category == Filter;
        }

        HasNoFilteredRows = editor.Rows.Count > 0 && editor.Rows.All(r => !r.IsShown);
    }

    private void RefreshDaySummary() => DaySummaryText = DayEditor?.SummaryText;

    // ----- Phase 40C: location status for a date or a date range (spec §24A.11) -----

    /// <summary>Opens the location on the row's date: clears the date's Closed choice, and adds an Open exception when the rule would not open it.</summary>
    [RelayCommand]
    private async Task OpenForDateAsync(PlacementRowViewModel? row)
    {
        if (row is null || EditorOf(row) is not { } editor)
        {
            return;
        }

        var withoutChoice = DateExceptions(row.LocationId, editor.Date).Aggregate(_rules, (rules, e) => rules.WithoutException(e.Id));
        var open = PlacementLocationRuleEvaluator.Evaluate(row.LocationId, editor.Date, editor.Hours, withoutChoice).Status == PlacementLocationStatus.Operating
            ? null
            : new PlacementLocationException(PlacementRuleSet.NewExceptionId(), row.LocationId, editor.Date, editor.Date, PlacementExceptionState.Open, _now());
        if (await ChooseForDateAsync(row, editor.Date, open).ConfigureAwait(true))
        {
            row.IsClosed = false;
            AfterStatusChange();
        }
    }

    /// <summary>Closes the location on the row's date (the date's own Closed choice, saved with the placement).</summary>
    [RelayCommand]
    private async Task CloseForDateAsync(PlacementRowViewModel? row)
    {
        if (row is null || EditorOf(row) is not { } editor)
        {
            return;
        }

        if (await ChooseForDateAsync(row, editor.Date, null).ConfigureAwait(true))
        {
            row.IsClosed = true;
            AfterStatusChange();
        }
    }

    /// <summary>Removes the date's own Open / Closed choice so the location's rule (or a range exception) decides again.</summary>
    [RelayCommand]
    private async Task FollowRuleForDateAsync(PlacementRowViewModel? row)
    {
        if (row is null || EditorOf(row) is not { } editor)
        {
            return;
        }

        if (await ChooseForDateAsync(row, editor.Date, null).ConfigureAwait(true))
        {
            row.IsClosed = false;
            AfterStatusChange();
        }
    }

    /// <summary>Resolves a conflict by clearing the names (only when the user asks).</summary>
    [RelayCommand]
    private void ClearNames(PlacementRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        row.Open = string.Empty;
        row.Close = string.Empty;
        AfterStatusChange();
    }

    public static IReadOnlyList<PlacementExceptionStateOption> ExceptionStateOptions { get; } = PlacementExceptionStateOption.All;

    /// <summary>The location whose date-range panel is open (Day view), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingRange), nameof(RangeTitle))]
    public partial PlacementRowViewModel? RangeRow { get; private set; }

    public bool IsEditingRange => RangeRow is not null;

    public string RangeTitle => RangeRow is null ? string.Empty : $"{RangeRow.Location}: status for a date range";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RangeFromForPicker), nameof(RangeError), nameof(HasRangeError))]
    public partial DateOnly RangeFrom { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RangeToForPicker), nameof(RangeError), nameof(HasRangeError))]
    public partial DateOnly RangeTo { get; set; }

    public DateTime? RangeFromForPicker
    {
        get => RangeFrom.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (value is { } picked)
            {
                RangeFrom = DateOnly.FromDateTime(picked);
            }
        }
    }

    public DateTime? RangeToForPicker
    {
        get => RangeTo.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (value is { } picked)
            {
                RangeTo = DateOnly.FromDateTime(picked);
            }
        }
    }

    [ObservableProperty]
    public partial PlacementExceptionStateOption RangeState { get; set; } = PlacementExceptionStateOption.All[1];

    public string? RangeError => RangeTo < RangeFrom ? "The last day is before the first day." : null;

    public bool HasRangeError => RangeError is not null;

    /// <summary>The location's saved exceptions (newest first), each removable.</summary>
    public ObservableCollection<PlacementExceptionItemViewModel> RangeExceptions { get; } = [];

    [ObservableProperty]
    public partial bool HasRangeExceptions { get; private set; }

    [RelayCommand]
    private void StartRange(PlacementRowViewModel? row)
    {
        if (row is null || EditorOf(row) is not { } editor)
        {
            return;
        }

        RangeRow = row;
        RangeFrom = editor.Date;
        RangeTo = editor.Date.AddDays(6);
        RangeState = PlacementExceptionStateOption.All[1];
        RefreshRangeExceptions();
    }

    [RelayCommand]
    private void CancelRange() => RangeRow = null;

    [RelayCommand]
    private async Task SaveRangeAsync()
    {
        if (RangeRow is not { } row || HasRangeError)
        {
            return;
        }

        var exception = new PlacementLocationException(PlacementRuleSet.NewExceptionId(), row.LocationId, RangeFrom, RangeTo, RangeState.State, _now());
        if (await UpdateRulesAsync(new PlacementAddExceptionChange(exception)).ConfigureAwait(true))
        {
            var span = RangeFrom == RangeTo ? RangeFrom.ToString("MMM d", UnitedStates) : $"{RangeFrom.ToString("MMM d", UnitedStates)} – {RangeTo.ToString("MMM d, yyyy", UnitedStates)}";
            RangeRow = null;
            AfterStatusChange();
            SetStatus($"{row.Location}: {RangeState.Label.ToLowerInvariant()} {span}.", isError: false);
        }
    }

    [RelayCommand]
    private async Task RemoveExceptionAsync(PlacementExceptionItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (await UpdateRulesAsync(new PlacementRemoveExceptionChange(item.Id)).ConfigureAwait(true))
        {
            RefreshRangeExceptions();
            AfterStatusChange();
        }
    }

    private void RefreshRangeExceptions()
    {
        RangeExceptions.Clear();
        if (RangeRow is { } row)
        {
            foreach (var exception in _rules.Exceptions.Where(e => e.LocationId == row.LocationId).OrderByDescending(e => e.From))
            {
                RangeExceptions.Add(new PlacementExceptionItemViewModel(exception));
            }
        }

        HasRangeExceptions = RangeExceptions.Count > 0;
    }

    private PlacementRowActions RowActions => field ??= new(OpenForDateCommand, CloseForDateCommand, FollowRuleForDateCommand, StartRangeCommand, ClearNamesCommand);

    private PlacementDayEditor? EditorOf(PlacementRowViewModel row) => _editors.FirstOrDefault(e => e.Rows.Contains(row));

    private PlacementLocationException[] DateExceptions(string locationId, DateOnly date) =>
        [.. _rules.Exceptions.Where(e => e.LocationId == locationId && e.IsSingleDate && e.From == date)];

    /// <summary>Replaces the date's own exception for a location (null: none).</summary>
    private Task<bool> ChooseForDateAsync(PlacementRowViewModel row, DateOnly date, PlacementLocationException? exception)
    {
        var current = DateExceptions(row.LocationId, date);
        return current.Length == 0 && exception is null
            ? Task.FromResult(true)
            : UpdateRulesAsync(new PlacementDateChoiceChange(row.LocationId, date, [.. current.Select(e => e.Id)], exception));
    }

    /// <summary>
    /// Saves one change to the rules (Phase 43D2A: never the whole rule set) and shows the rules as saved afterwards. False, with
    /// the reason in the status line, when it can't be saved or the same choice was changed elsewhere; nothing is then changed.
    /// </summary>
    private async Task<bool> UpdateRulesAsync(PlacementRuleChange change)
    {
        if (IsBlockedByRestore())
        {
            return false;
        }

        var edit = new PlacementRulesEdit([change]);
        PlacementRulesEditResult result;
        if (_rulesStore is null)
        {
            result = edit.ApplyTo(_rules);
        }
        else
        {
            if (!_rulesChangeable)
            {
                SetStatus(_rulesReadable
                    ? "Two entries in the location rules file on this computer share one id, so date and range choices can't be saved."
                    : "The location rules file on this computer couldn't be read, so date and range choices can't be saved.", isError: true);
                return false;
            }

            try
            {
                result = await _rulesStore.ApplyEditAsync(edit).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError("Placement rules could not be saved ({ExceptionType}).", ex.GetType().Name);
                SetStatus("Couldn't save that change on this computer. Nothing was changed.", isError: true);
                return false;
            }
        }

        _rules = result.Rules;
        foreach (var editor in _editors)
        {
            editor.ApplyRules(_rules);
        }

        if (result.Conflicts.Count > 0)
        {
            AfterStatusChange();
            SetStatus("The choice for this date was changed elsewhere after you opened it. It is shown now and yours wasn't saved. Choose again if it should be different.", isError: true);
            return false;
        }

        return true;
    }

    private void AfterStatusChange()
    {
        ApplyFilter();
        RefreshDaySummary();
        RefreshDuplicateWarning();
        if (Mode == PlacementViewMode.Week)
        {
            RefreshWeekSummary();
        }
        else
        {
            SchedulePreview(immediate: true);
        }
    }

    // ----- Phase 40C: Edit hours in Passdown (D5) -----

    /// <summary>Asks the shell to open Passdown on this date — the one Placement action that changes the Passdown date, because the user chose it.</summary>
    public event EventHandler<DateOnly>? OpenPassdownRequested;

    [RelayCommand]
    private async Task EditHoursInPassdownAsync()
    {
        if (DayEditor is not { } editor || !await FlushAsync().ConfigureAwait(true))
        {
            return;
        }

        OpenPassdownRequested?.Invoke(this, editor.Date);
    }

    // ----- Week view -----

    public ObservableCollection<PlacementDayEditor> WeekDays { get; } = [];

    public ObservableCollection<PlacementWeekRowViewModel> WeekRows { get; } = [];

    public ObservableCollection<PlacementWeekBreakerRowViewModel> WeekBreakerRows { get; } = [];

    /// <summary>Phase 40D polish: "2 operating days · 5 closed days" over the whole week, from park hours only (Week view).</summary>
    [ObservableProperty]
    public partial string? WeekSummaryText { get; private set; }

    /// <summary>Phase 40C (spec §24A.13): how many date columns Week view shows (closed dates may be hidden).</summary>
    [ObservableProperty]
    public partial int WeekColumnCount { get; private set; } = 7;

    /// <summary>
    /// Phase 40C: confirmed park-closed dates with nothing placed are hidden in Week view unless this is on. Buyout,
    /// manual-hours and unknown-hours dates, and any date with names, are never hidden. Not remembered.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClosedDaysToggleText))]
    public partial bool ShowClosedDays { get; private set; }

    public string ClosedDaysToggleText => ShowClosedDays ? "Hide closed days" : "Show closed days";

    /// <summary>"Park closed Mon 12, Tue 13 — hidden" or "Park closed Mon 12" while shown; null when the week has none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasClosedDays))]
    public partial string? ClosedDaysText { get; private set; }

    public bool HasClosedDays => ClosedDaysText is not null;

    [RelayCommand]
    private void ToggleClosedDays()
    {
        ShowClosedDays = !ShowClosedDays;
        if (Mode == PlacementViewMode.Week)
        {
            LayOutWeek();
        }
    }

    // ----- Overview (Phase 40C Milestone F; replaces Month) -----

    /// <summary>Upcoming / History lists, search and the selected date's details (spec §24A.2).</summary>
    public PlacementOverviewViewModel Overview { get; }

    // ----- Insights (Phase 44B2, spec §24A.15) -----

    /// <summary>People, Locations and Names to check: read-only counts of the saved placements before today.</summary>
    public PlacementInsightsViewModel Insights { get; }

    // ----- Shared -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDuplicateWarning))]
    public partial string? DuplicateWarning { get; private set; }

    public bool HasDuplicateWarning => !string.IsNullOrEmpty(DuplicateWarning);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string? StatusMessage { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    public bool HasStatusMessage => !string.IsNullOrEmpty(StatusMessage);

    // ----- Edit locations -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingPlacement), nameof(IsDayEditing), nameof(IsWeekEditing), nameof(IsOverviewShown), nameof(IsInsightsShown), nameof(IsDayPreviewShown), nameof(IsRosterPanelShown), nameof(IsRosterPanelCommandAvailable))]
    public partial bool IsEditingLocations { get; private set; }

    public bool IsEditingPlacement => !IsEditingLocations && !IsImporting && !IsRestoreUnfinished;

    public ObservableCollection<PlacementLocationEditorViewModel> LocationEditors { get; } = [];

    // ----- Import -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingPlacement), nameof(IsDayEditing), nameof(IsWeekEditing), nameof(IsOverviewShown), nameof(IsInsightsShown), nameof(IsDayPreviewShown), nameof(IsRosterPanelShown), nameof(IsRosterPanelCommandAvailable))]
    public partial bool IsImporting { get; private set; }

    public bool CanImport => _workbookReader is not null && _workbookPicker is not null;

    [ObservableProperty]
    public partial string? ImportSummary { get; private set; }

    /// <summary>RC.19 Stage 9: where each location's names come from, or that the sheet doesn't have it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImportRows))]
    public partial IReadOnlyList<PlacementImportRow> ImportRows { get; private set; } = [];

    public bool HasImportRows => ImportRows.Count > 0;

    /// <summary>RC.19 Stage 9: what has names in the sheet and isn't imported, one line each.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImportNotes))]
    public partial IReadOnlyList<string> ImportNotes { get; private set; } = [];

    public bool HasImportNotes => ImportNotes.Count > 0;

    [ObservableProperty]
    public partial IReadOnlyList<string> ImportSheets { get; private set; } = [];

    [ObservableProperty]
    public partial string? ImportSheet { get; set; }

    [ObservableProperty]
    public partial bool CanConfirmImport { get; private set; }

    /// <summary>Completes when the most recently scheduled save has finished (tests).</summary>
    internal Task PendingSave { get; private set; } = Task.CompletedTask;

    /// <summary>Completes when the most recently scheduled preview render has finished (tests).</summary>
    internal Task PendingPreview { get; private set; } = Task.CompletedTask;

    /// <summary>Completes when the most recent activation or view load has finished (tests, fixtures).</summary>
    internal Task PendingLoad { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// The section was shown. The first time it opens Week view on the current week; afterwards it keeps its view and date
    /// and re-reads saved hours and placement (another device's import or the Calendar's newer hours show), except while it
    /// holds entries that could not be saved.
    /// </summary>
    /// <param name="day">RC.19 Stage 4: opens this date in Day view, unless entries that aren't saved keep their own date on screen.</param>
    public Task ActivateAsync(DateOnly? day = null)
    {
        _isShown = true;
        PendingLoad = ActivateCoreAsync(day);
        return PendingLoad;
    }

    private async Task ActivateCoreAsync(DateOnly? day)
    {
        if (CheckRestore())
        {
            return; // nothing is read, tried again or shown until the files belong together
        }

        // Phase 43D1: entries that could not be saved when the section was left are tried again, and stay on screen if they
        // still can't be saved, instead of being replaced by the re-read.
        // Phase 43D2A: so does a name that isn't allowed (unless the roster allows it by now, and it can be saved).
        foreach (var editor in _editors.Where(e => !e.PendingEdit().IsEmpty))
        {
            editor.IsDirty = true;
        }

        if (!await SaveNowAsync().ConfigureAwait(true) || ShowHeldEntries())
        {
            return;
        }

        if (!_activated)
        {
            _activated = true;
            Date = _today();
            Mode = PlacementViewMode.Day; // Phase 40C (spec §24A.13): Day is the default view.
            await LoadDisplayPreferencesAsync().ConfigureAwait(true);
        }

        if (day is { } asked)
        {
            StatusMessage = null;
            Mode = PlacementViewMode.Day;
            Date = asked;
        }

        _hoursByMonth.Clear();
        _locations = await _store.LoadLocationsAsync().ConfigureAwait(true);
        await LoadRulesAsync().ConfigureAwait(true);
        KnownNames = await _store.LoadKnownNamesAsync().ConfigureAwait(true);
        if (_roster is not null)
        {
            await _roster.EnsureLoadedAsync().ConfigureAwait(true);
        }

        Names.Today = _today();
        Names.Update(_roster?.Current, KnownNames);
        await RecoverAsync().ConfigureAwait(true);
        await LoadAsync().ConfigureAwait(true);
        await RefreshFileProblemAsync().ConfigureAwait(true);
    }

    // ----- Phase 43D2A: a placement file that can't be read is never shown as a date with nothing placed -----

    private string? _fileProblem;

    private async Task RefreshFileProblemAsync()
    {
        _fileProblem = await _store.CheckAsync().ConfigureAwait(true) switch
        {
            PlacementFileStatus.Malformed => "The placement file on this computer couldn't be read, so saved placements can't be shown or changed. The file was left as it is.",
            PlacementFileStatus.UnsupportedVersion => "The placement file on this computer is from a newer version of this app, so saved placements can't be shown or changed here. The file was left as it is.",
            PlacementFileStatus.Inaccessible => "The placement file on this computer couldn't be opened, so saved placements can't be shown now. Leave Placement and come back to try again.",
            PlacementFileStatus.ConflictingIds => "Two locations in the placement file share one id, so locations can't be changed here. Placements still save. The file was left as it is.",
            _ => null,
        };
        if (_fileProblem is not null)
        {
            SetStatus(_fileProblem, isError: true);
        }
    }

    // ----- Phase 43D2A: entries that could not be saved survive closing the app -----

    private readonly IPlacementRecoveryStore? _recovery;

    /// <summary>Kept entries whose date isn't on screen.</summary>
    private readonly List<PlacementDayEdit> _recovered = [];

    private bool _recoveryRead;
    private IReadOnlyList<PlacementDayEdit> _kept = [];

    /// <summary>False when something typed is neither saved nor kept for the next start: closing now would lose it.</summary>
    internal bool IsEverythingKept { get; private set; } = true;

    private Task<PlacementRecoveryLoadResult>? _earlier;

    /// <summary>Entries an earlier run kept, while this screen hasn't been opened. An update waits for them; closing doesn't, they stay kept.</summary>
    internal bool HasEarlierEntries => !_recoveryRead && _earlier is { IsCompletedSuccessfully: true, Result.Edits.Count: > 0 };

    internal Task LookForEarlierEntriesAsync() => _recovery is null || _recoveryRead ? Task.CompletedTask : _earlier ??= _recovery.LoadAsync();

    /// <summary>
    /// Once per run: entries the last run couldn't save are tried again, each through an editor of its own date, so every rule
    /// that applies to typing applies here. What still can't be saved is opened on its date with its reason and choices.
    /// </summary>
    private async Task RecoverAsync()
    {
        if (_recovery is null || _recoveryRead)
        {
            return;
        }

        _recoveryRead = true;
        var found = await (_earlier ??= _recovery.LoadAsync()).ConfigureAwait(true);
        var saved = new SortedSet<DateOnly>();
        foreach (var edit in found.Edits)
        {
            var editor = await RestoredEditorAsync(edit).ConfigureAwait(true);
            if (await TrySaveAsync(editor).ConfigureAwait(true) && editor.Conflicts.Count == 0 && editor.UnsavedEdit().IsEmpty)
            {
                saved.Add(edit.Date);
            }
            else
            {
                _recovered.Add(editor.UnsavedEdit());
            }
        }

        if (found.Edits.Count > 0)
        {
            await KeepUnsavedAsync(force: true).ConfigureAwait(true);
            KnownNames = await _store.LoadKnownNamesAsync().ConfigureAwait(true);
            Names.Update(_roster?.Current, KnownNames);
        }

        if (_recovered.Count > 0)
        {
            Mode = PlacementViewMode.Day;
            Date = _recovered[0].Date;
        }

        _recoveryNotice = saved.Count > 0
            ? $"Entries that weren't saved last time are saved now ({string.Join(", ", saved.Select(d => d.ToString("ddd, MMM d", UnitedStates)))})."
            : null;
        if (found.UnreadableFiles > 0)
        {
            _recoveryNotice = ((_recoveryNotice ?? string.Empty) + " A file with unsaved entries from an earlier run couldn't be read. It was kept as it is.").Trim();
        }
    }

    private string? _recoveryNotice;

    private async Task<PlacementDayEditor> RestoredEditorAsync(PlacementDayEdit edit)
    {
        // A location the list no longer has is shown by its id, so the entry can still be seen and decided.
        var unknown = edit.Fields.Select(f => f.Field).Where(f => f.Kind != PlacementFieldKind.Breaker && _locations.All(l => l.Id != f.LocationId))
            .Select(f => f.LocationId).Distinct().ToArray();
        if (unknown.Length > 0)
        {
            _locations = [.. _locations, .. unknown.Select(id => new PlacementLocation(id, id, IsHidden: true))];
        }

        var day = await _store.LoadDayAsync(edit.Date).ConfigureAwait(true);
        var editor = new PlacementDayEditor(edit.Date, await HoursAsync(edit.Date).ConfigureAwait(true), _today(), _ => { }, RowActions, Names);
        editor.Load(ShownLocations([day], edit), Colors(), day, _rules);
        editor.Restore(edit);
        return editor;
    }

    /// <summary>A loaded date gets back an entry kept for it (one at a time when two kept entries are about the same date).</summary>
    private PlacementDayEdit? TakeRecovered(DateOnly date)
    {
        var edit = _recovered.FirstOrDefault(e => e.Date == date);
        if (edit is not null)
        {
            _recovered.Remove(edit);
        }

        return edit;
    }

    /// <summary>After a date with kept entries was loaded: evaluates them, so a conflict or a held name shows its reason and choices.</summary>
    private async Task EvaluateRestoredAsync()
    {
        if (await SaveNowAsync().ConfigureAwait(true))
        {
            ShowHeldEntries();
        }
    }

    /// <summary>
    /// Keeps what is typed but not saved, when there is any; writes nothing on the ordinary path, where every entry was saved.
    /// Called with every save, so what is kept is never older than the last save attempt.
    /// </summary>
    private async Task KeepUnsavedAsync(bool force = false)
    {
        if (_recovery is null)
        {
            return;
        }

        var unsaved = UnsavedEdits(isWithTyped: false);
        if (!force && IsEverythingKept && Same(unsaved, _kept))
        {
            return;
        }

        try
        {
            await _recovery.SaveAsync(unsaved).ConfigureAwait(true);
            _kept = unsaved;
            IsEverythingKept = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            IsEverythingKept = unsaved.Length == 0;
            _logger?.LogError("Unsaved placement entries could not be kept ({ExceptionType}).", ex.GetType().Name);
        }
    }

    private PlacementDayEdit[] UnsavedEdits(bool isWithTyped) =>
        [.. _editors.Where(e => (isWithTyped && e.IsDirty) || e.HasFailedSave || e.Conflicts.Count > 0 || e.HasBlockedEntries).Select(e => e.UnsavedEdit()).Where(e => !e.IsEmpty), .. _recovered];

    private static bool Same(IReadOnlyList<PlacementDayEdit> one, IReadOnlyList<PlacementDayEdit> other) =>
        one.Count == other.Count && one.Zip(other).All(p => p.First.Date == p.Second.Date && p.First.IsAllOrNothing == p.Second.IsAllOrNothing && p.First.Fields.SequenceEqual(p.Second.Fields));

    /// <summary>Closing the app: saves what can be saved and keeps the rest. False only when something typed would be lost.</summary>
    internal async Task<bool> FlushForCloseAsync() => await FlushAsync().ConfigureAwait(true) || !HasEntriesToLose;

    /// <summary>Phase 40C: the location rules, colours and exceptions in effect (for the views and the picture).</summary>
    internal PlacementRuleSet Rules => _rules;

    /// <summary>Phase 40C: false when the rules file exists but could not be read; rules then show as manual and cannot be changed.</summary>
    public bool CanEditRules => _rulesStore is not null && _rulesChangeable;

    /// <summary>
    /// Phase 40C (spec §24A.12): reads the rules file. The first time, every location's current colour is written to it
    /// once, so colours stop depending on list order. Never throws.
    /// </summary>
    private async Task LoadRulesAsync()
    {
        if (_rulesStore is null)
        {
            _rules = PlacementRuleSet.Defaults;
            _rulesReadable = _rulesChangeable = true;
            return;
        }

        var loaded = await _rulesStore.LoadAsync().ConfigureAwait(true);
        _rules = loaded.Rules;
        _rulesReadable = loaded.IsReadable;
        _rulesChangeable = loaded.Status is PlacementFileStatus.Missing or PlacementFileStatus.Valid;
        OnPropertyChanged(nameof(CanEditRules));
        if (!_rulesReadable)
        {
            SetStatus("The location rules file on this computer couldn't be read, so every location shows as manual. Placements are not affected.", isError: true);
            return;
        }

        if (!_rulesChangeable)
        {
            SetStatus("Two entries in the location rules file on this computer share one id, so operating rules can't be changed here. The file was left as it is.", isError: true);
            return;
        }

        var colors = MissingColors(_rules, _locations);
        if (colors.Count > 0)
        {
            try
            {
                _rules = (await _rulesStore.ApplyEditAsync(new PlacementRulesEdit(colors)).ConfigureAwait(true)).Rules;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Colours keep being computed as before; nothing is lost.
                _logger?.LogWarning("Placement location colours could not be saved ({ExceptionType}).", ex.GetType().Name);
            }
        }
    }

    /// <summary>The colour each location without a stored one shows now.</summary>
    private static List<PlacementRuleChange> MissingColors(PlacementRuleSet rules, IReadOnlyList<PlacementLocation> locations)
    {
        var withColors = FreezeColors(rules, locations);
        return [.. locations.Where(l => rules.For(l.Id)?.ColorHex is null).Select(l => new PlacementMissingColorChange(l.Id, withColors.For(l.Id)!.ColorHex!))];
    }

    /// <summary>Stores the colour each location shows now, for every location that has none stored yet.</summary>
    internal static PlacementRuleSet FreezeColors(PlacementRuleSet rules, IReadOnlyList<PlacementLocation> locations)
    {
        var colors = PlacementTableBuilder.ColorsFor(locations, rules);
        var result = rules;
        foreach (var location in locations)
        {
            if (result.For(location.Id)?.ColorHex is null)
            {
                result = result.WithColor(location.Id, colors[location.Id]);
            }
        }

        return result;
    }

    private IReadOnlyDictionary<string, string> Colors() => PlacementTableBuilder.ColorsFor(_locations, _rules);

    /// <summary>The section was left: saves anything typed. False when the save failed (entries stay on screen).</summary>
    public Task<bool> DeactivateAsync()
    {
        _isShown = false;
        return FlushAsync();
    }

    /// <summary>RC.19 Stage 4 (spec §24.3): the Morning Message date "Edit placement" came from, until Placement is left.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReturnToMessage))]
    public partial DateOnly? MessageDate { get; internal set; }

    public bool CanReturnToMessage => MessageDate is not null;

    public event EventHandler<DateOnly>? ReturnToMessageRequested;

    /// <summary>Saves first, so the message shows the new name. What can't be saved stays here with its reason.</summary>
    [RelayCommand]
    private async Task ReturnToMessageAsync()
    {
        if (await FlushAsync().ConfigureAwait(true) && _isShown && MessageDate is { } date)
        {
            ReturnToMessageRequested?.Invoke(this, date);
        }
    }

    [RelayCommand]
    private Task ShowDayAsync() => SwitchAsync(PlacementViewMode.Day, Date);

    [RelayCommand]
    private Task ShowWeekAsync() => SwitchAsync(PlacementViewMode.Week, Date);

    [RelayCommand]
    private Task ShowOverviewAsync() => SwitchAsync(PlacementViewMode.Overview, Date);

    [RelayCommand]
    private Task ShowInsightsAsync() => SwitchAsync(PlacementViewMode.Insights, Date);

    [RelayCommand]
    private Task PreviousAsync() => SwitchAsync(Mode, Step(-1));

    [RelayCommand]
    private Task NextAsync() => SwitchAsync(Mode, Step(+1));

    [RelayCommand]
    private Task TodayAsync() => SwitchAsync(Mode, _today());

    /// <summary>Week view: a date's header opens that date in Day view.</summary>
    [RelayCommand]
    private Task OpenDayAsync(PlacementDayEditor? day) => day is null ? Task.CompletedTask : SwitchAsync(PlacementViewMode.Day, day.Date);


    private DateOnly Step(int direction) => Mode switch
    {
        PlacementViewMode.Day => Date.AddDays(direction),
        PlacementViewMode.Overview => new DateOnly(Date.Year, Date.Month, 1).AddMonths(direction),
        PlacementViewMode.Insights => Date,
        _ => Date.AddDays(7 * direction),
    };

    private async Task SwitchAsync(PlacementViewMode mode, DateOnly date)
    {
        if (!await FlushAsync().ConfigureAwait(true))
        {
            return; // keeps the unsaved entries on screen; the status says why.
        }

        StatusMessage = null;
        Mode = mode;
        Date = date;
        PendingLoad = LoadAsync();
        await PendingLoad.ConfigureAwait(true);
        if (_fileProblem is not null)
        {
            await RefreshFileProblemAsync().ConfigureAwait(true);
        }
    }

    // ----- Planning helpers -----

    /// <summary>Day view: replaces this date's placement with the most recent earlier date that has one (spec §24A.5).</summary>
    [RelayCommand]
    private async Task CopyFromPreviousAsync()
    {
        if (IsBlockedByRestore())
        {
            return;
        }

        if (DayEditor is not { } editor)
        {
            return;
        }

        var previous = await _store.LoadMostRecentBeforeAsync(editor.Date).ConfigureAwait(true);
        if (DayEditor != editor)
        {
            return;
        }

        if (previous is not { } found)
        {
            SetStatus(_fileProblem ?? "No earlier date has a placement to copy.", isError: _fileProblem is not null);
            return;
        }

        // Phase 40C (spec §24A.13, D7): the destination's park operation and location rules decide what is copied.
        var plan = PlacementCopyPlanner.Plan(found.Day, editor.Date, editor.Hours, _rules, CopyRoster);
        if (plan.ParkClosed)
        {
            SetStatus("The park is closed on this date, so nothing was copied. Use Open for this date on a location to plan it anyway.", isError: false);
            return;
        }

        // Phase 43D1: one change to the whole date, compared with the date as it was read when it is saved.
        editor.Replace(ShownLocations([plan.Day]), Colors(), plan.Day, _rules);
        OnEditorEdited(editor);
        ApplyFilter();
        var from = found.Date.ToString("dddd, MMMM d", UnitedStates);
        var closedSkips = plan.Skipped.Where(k => !k.IsEligibility).Select(k => $"{LocationName(k.LocationId)} ({Lower(k.Reason)})").ToArray();
        var rosterSkips = plan.Skipped.Where(k => k.IsEligibility).Select(k => $"{LocationName(k.LocationId)} ({k.Reason})").Distinct().ToArray();
        var message = $"Copied from {from}.";
        message += closedSkips.Length > 0 ? $" Not copied: {string.Join("; ", closedSkips)}." : string.Empty;
        message += rosterSkips.Length > 0 ? $" Left out by the roster: {string.Join("; ", rosterSkips)}." : string.Empty;
        SetStatus(plan.Skipped.Count == 0 ? $"Copied from {from}. Change what's different." : message, isError: false);
    }

    /// <summary>Copies the shown Monday–Sunday week into the next week, only into dates with no placement (spec §24A.5).</summary>
    [RelayCommand]
    private async Task CopyWeekToNextWeekAsync()
    {
        if (IsBlockedByRestore())
        {
            return;
        }

        if (!await FlushAsync().ConfigureAwait(true))
        {
            return;
        }

        var monday = WeekStart;
        var week = await _store.LoadRangeAsync(monday, monday.AddDays(6)).ConfigureAwait(true);
        if (week.Count == 0)
        {
            SetStatus(_fileProblem ?? "This week has no placement to copy.", isError: _fileProblem is not null);
            return;
        }

        // Phase 40C (spec §24A.13, D7): each destination date's park operation and location rules decide what is copied.
        var plans = new List<PlacementCopyPlan>();
        foreach (var (date, day) in week.OrderBy(p => p.Key))
        {
            var destination = date.AddDays(7);
            plans.Add(PlacementCopyPlanner.Plan(day, destination, await HoursAsync(destination).ConfigureAwait(true), _rules, CopyRoster));
        }

        try
        {
            var writable = plans.Where(p => !p.IsEmpty).ToArray();
            PlacementDaysSaved? result = null;
            var saved = writable.Length == 0
                ? (IReadOnlyCollection<DateOnly>)[]
                : (result = await _store.SaveDaysIfEmptyAsync(writable.ToDictionary(p => p.Date, p => p.Day)).ConfigureAwait(true)).Dates;
            plans.RemoveAll(p => !saved.Contains(p.Date) && result?.LeftOut.Any(l => l.Date == p.Date) == true); // nothing was left to copy
            SetStatus(CopyWeekResult(monday.AddDays(7), plans, saved) + LeftOutText(result?.LeftOut), isError: false);
            await ReloadRosterAsync(result?.LeftOut).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError("Placement week copy failed ({ExceptionType}).", ex.GetType().Name);
            SetStatus("Couldn't copy the week. Nothing was changed.", isError: true);
        }
    }

    /// <summary>Day view: places the date's picture on the clipboard (spec §24A.6).</summary>
    [RelayCommand]
    private async Task CopyImageAsync()
    {
        if (IsBlockedByRestore())
        {
            return;
        }

        if (DayEditor is not { } editor)
        {
            return;
        }

        if (editor.Table(_locations, _rules).IsEmpty)
        {
            SetStatus("Add a name first. There's nothing to copy for this date yet.", isError: false);
            return;
        }

        // Phase 43D1: the picture is taken after the save (which may have brought in a newer saved value), and an entry that
        // isn't saved is said so instead of being hidden behind "copied".
        var saved = await FlushAsync().ConfigureAwait(true);
        var problem = saved ? null : StatusMessage;
        var table = editor.Table(_locations, _rules);
        if (_imageCopier is not { IsSupported: true } copier)
        {
            SetStatus("Copying the placement picture works on Windows.", isError: true);
            return;
        }

        try
        {
            var png = await Task.Run(() => _renderPng(table)).ConfigureAwait(true);
            await copier.CopyAsync(png).ConfigureAwait(true);
            SetStatus(problem is null ? "Placement picture copied. Paste it into Teams." : $"Placement picture copied. {problem}", isError: problem is not null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError("Placement picture copy failed ({ExceptionType}).", ex.GetType().Name);
            SetStatus("Couldn't copy the picture to the clipboard. Try again.", isError: true);
        }
    }

    // ----- Edit locations -----

    [RelayCommand]
    private async Task EditLocationsAsync()
    {
        if (IsBlockedByRestore())
        {
            return;
        }

        if (!await FlushAsync().ConfigureAwait(true))
        {
            return;
        }

        LocationEditors.Clear();
        _locationsBefore = _locations;
        _rulesBefore = _rules;
        RulesEffectiveFrom = _today();
        var colors = Colors();
        foreach (var location in _locations)
        {
            LocationEditors.Add(new PlacementLocationEditorViewModel(location.Id, location.Name, location.IsHidden, _rules.RuleOn(location.Id, RulesEffectiveFrom), colors[location.Id]));
        }

        IsImporting = false;
        IsEditingLocations = true;
        StatusMessage = null;
    }

    /// <summary>Phase 43D2A: the locations and rules the open editor started from; only what differs from them is saved.</summary>
    private IReadOnlyList<PlacementLocation> _locationsBefore = [];
    private PlacementRuleSet _rulesBefore = PlacementRuleSet.Empty;

    [RelayCommand]
    private void AddLocation() =>
        LocationEditors.Add(new PlacementLocationEditorViewModel(PlacementDefaults.NewLocationId(), "New location", isHidden: false));

    /// <summary>
    /// Phase 40C (spec §24A.12): rule changes apply from this date on (today by default); earlier dates keep the status
    /// they had.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RulesEffectiveFromForPicker))]
    public partial DateOnly RulesEffectiveFrom { get; set; }

    public DateTime? RulesEffectiveFromForPicker
    {
        get => RulesEffectiveFrom.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (value is { } picked)
            {
                RulesEffectiveFrom = DateOnly.FromDateTime(picked);
            }
        }
    }

    /// <summary>Today, for "Add date range" (the new range starts today when the location has none).</summary>
    public DateOnly TodayDate => _today();

    [RelayCommand]
    private void MoveLocationUp(PlacementLocationEditorViewModel? editor) => MoveLocation(editor, -1);

    [RelayCommand]
    private void MoveLocationDown(PlacementLocationEditorViewModel? editor) => MoveLocation(editor, +1);

    [RelayCommand]
    private async Task SaveLocationsAsync()
    {
        if (IsBlockedByRestore())
        {
            return;
        }

        if (LocationEditors.FirstOrDefault(e => e.HasError) is { } invalid)
        {
            invalid.IsExpanded = true;
            SetStatus(invalid.Error!, isError: true);
            return;
        }

        var locations = LocationEditors
            .Select(e => new PlacementLocation(e.Id, string.IsNullOrWhiteSpace(e.Name) ? e.OriginalName : e.Name.Trim(), e.IsHidden))
            .Where(l => !string.IsNullOrWhiteSpace(l.Name))
            .ToArray();
        var edit = new PlacementLocationsEdit(_locationsBefore, locations);
        PlacementLocationsEditResult result;
        try
        {
            result = await _store.ApplyLocationsEditAsync(edit).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError("Placement locations could not be saved ({ExceptionType}).", ex.GetType().Name);
            SetStatus("Couldn't save the locations on this computer. Nothing was changed.", isError: true);
            return;
        }

        if (result.Conflicts.Count > 0)
        {
            // The editor stays open with everything typed. Saving again is the user's answer to what the message says.
            _locationsBefore = edit.AcknowledgedBefore(result);
            _locations = result.Locations;
            SetStatus(LocationConflictText(result.Conflicts), isError: true);
            return;
        }

        _locations = result.Locations;
        _locationsBefore = locations;
        var rulesSaved = await SaveRulesAsync().ConfigureAwait(true);
        if (rulesSaved == RulesSave.Conflict)
        {
            return;
        }

        IsEditingLocations = false;
        await LoadAsync().ConfigureAwait(true);
        SetStatus(
            rulesSaved == RulesSave.Saved ? "Locations and operating rules saved." : "Locations saved, but the operating rules couldn't be saved on this computer. They are unchanged.",
            isError: rulesSaved != RulesSave.Saved);
    }

    private static string LocationConflictText(IReadOnlyList<PlacementLocationConflict> conflicts)
    {
        var first = conflicts[0];
        var what = first.Kind switch
        {
            PlacementLocationConflictKind.Order => "The order of the locations was changed",
            PlacementLocationConflictKind.Missing => $"{first.Wanted!.Name} was removed",
            _ => $"The location you named {first.Wanted!.Name} was renamed to {first.Saved!.Name}",
        };
        var more = conflicts.Count > 1 ? $" {conflicts.Count - 1} more changed too." : string.Empty;
        return $"{what} after you opened this.{more} Nothing was saved. Save again to use your version, or Cancel to keep the saved one.";
    }

    private enum RulesSave
    {
        Saved,
        Failed,
        Conflict,
    }

    /// <summary>Phase 40C: saves each edited rule from <see cref="RulesEffectiveFrom"/> and colours for new locations.</summary>
    private async Task<RulesSave> SaveRulesAsync()
    {
        if (_rulesStore is null || !_rulesChangeable)
        {
            return _rulesStore is null || LocationEditors.All(e => e.ToRule().SameAs(e.OriginalRule)) ? RulesSave.Saved : RulesSave.Failed;
        }

        var changes = LocationEditors
            .Select(e => (e.Id, Rule: e.ToRule()))
            .Where(e => !e.Rule.SameAs(_rulesBefore.RuleOn(e.Id, RulesEffectiveFrom)))
            .Select(e => (PlacementRuleChange)new PlacementLocationRuleChange(e.Id, _rulesBefore.For(e.Id)?.Versions ?? [], e.Rule, RulesEffectiveFrom))
            .Concat(MissingColors(_rules, _locations))
            .ToArray();
        if (changes.Length == 0)
        {
            return RulesSave.Saved;
        }

        try
        {
            var result = await _rulesStore.ApplyEditAsync(new PlacementRulesEdit(changes)).ConfigureAwait(true);
            _rules = result.Rules;
            if (result.Conflicts.Count == 0)
            {
                return RulesSave.Saved;
            }

            var ids = result.Conflicts.OfType<PlacementLocationRuleChange>().Select(c => c.LocationId).ToArray();
            _rulesBefore = ids.Aggregate(_rulesBefore, (before, id) => before.WithLocationFrom(result.Rules, id));
            SetStatus($"The operating rule of {string.Join(", ", ids.Select(LocationName))} was changed after you opened this. The locations are saved, but no operating rule is. " +
                "Save again to use your rules, or Cancel to keep the saved ones.", isError: true);
            return RulesSave.Conflict;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError("Placement rules could not be saved ({ExceptionType}).", ex.GetType().Name);
            return RulesSave.Failed;
        }
    }

    /// <summary>Asks before changed locations are given up; set by the shell. Without one, Cancel gives them up.</summary>
    internal UnsavedQuestionViewModel? Question { get; set; }

    [RelayCommand]
    private async Task CancelLocationsAsync()
    {
        if (Question is { } question && HasUnsavedLocations)
        {
            var isGivenUp = false;
            await question.LeaveAsync(() => { }, new UnsavedEditor(
                () => HasUnsavedLocations ? new UnsavedEntry("Placement locations", "Changed") : null,
                async () =>
                {
                    await SaveLocationsCommand.ExecuteAsync(null).ConfigureAwait(true);
                    return !IsEditingLocations;
                },
                () => isGivenUp = true)).ConfigureAwait(true);
            if (!isGivenUp)
            {
                return;
            }
        }

        IsEditingLocations = false;
        StatusMessage = null;
        if (!ReferenceEquals(_locations, _locationsShown) || !ReferenceEquals(_rules, _rulesShown))
        {
            await LoadAsync().ConfigureAwait(true); // a save that ran into a newer change has already brought in what is saved
        }
    }

    // ----- Import -----

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (IsBlockedByRestore())
        {
            return;
        }

        if (_workbookPicker is null || _workbookReader is null)
        {
            return;
        }

        if (!await FlushAsync().ConfigureAwait(true))
        {
            return;
        }

        var path = await _workbookPicker.PickAsync().ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        _importPath = path;
        IsEditingLocations = false;
        IsImporting = true;
        StatusMessage = null;
        await ReadImportAsync(sheet: null).ConfigureAwait(true);
    }

    partial void OnImportSheetChanged(string? value)
    {
        if (IsImporting && value is not null && _importResult is { } current && value != current.SheetName)
        {
            _ = ReadImportAsync(value);
        }
    }

    [RelayCommand]
    private async Task ConfirmImportAsync()
    {
        if (IsBlockedByRestore())
        {
            return;
        }

        if (_importResult is not { HasDays: true } result)
        {
            return;
        }

        try
        {
            // Phase 43D4A (owner decision 4): the workbook is no way around the Admissions One rule. Past dates are a record and stay as written.
            var (saved, leftOut) = await _store.SaveDaysIfEmptyAsync(result.Days, _today()).ConfigureAwait(true);
            var emptied = leftOut.Select(l => l.Date).Distinct().Count(d => !saved.Contains(d));
            var kept = result.Days.Count - saved.Count - emptied;
            IsImporting = false;
            _importResult = null;
            KnownNames = await _store.LoadKnownNamesAsync().ConfigureAwait(true);
            Names.Update(knownNames: KnownNames);
            await LoadAsync().ConfigureAwait(true);
            SetStatus(
                (kept == 0
                    ? $"Imported {Days(saved.Count)} from sheet {result.SheetName}."
                    : $"Imported {Days(saved.Count)} from sheet {result.SheetName}. {Days(kept)} already had a placement here and {(kept == 1 ? "was" : "were")} kept.") + LeftOutText(leftOut),
                isError: false);
            await ReloadRosterAsync(leftOut).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError("Placement import could not be saved ({ExceptionType}).", ex.GetType().Name);
            SetStatus("Couldn't save the imported placement on this computer. Nothing was changed.", isError: true);
        }
    }

    [RelayCommand]
    private void CancelImport()
    {
        IsImporting = false;
        _importResult = null;
        StatusMessage = null;
    }

    private async Task ReadImportAsync(string? sheet)
    {
        if (_workbookReader is null || _importPath is null)
        {
            return;
        }

        CanConfirmImport = false;
        ImportSummary = "Reading the workbook…";
        (ImportRows, ImportNotes) = ([], []);
        try
        {
            var result = await _workbookReader.ReadAsync(_importPath, sheet, _locations).ConfigureAwait(true);
            _importResult = result;
            ImportSheets = result.AvailableSheets;
            ImportSheet = result.SheetName;
            (ImportRows, ImportNotes) = PlacementImportRow.Describe(result, _locations);
            if (!result.HasDays)
            {
                ImportSummary = $"Sheet {result.SheetName} has no placement this app can read. It looks for the location names in row 1, Open and Close in row 2, and dates in column A.";
                return;
            }

            var existing = await _store.LoadRangeAsync(result.FirstDate!.Value, result.LastDate!.Value).ConfigureAwait(true);
            var alreadyHere = result.Days.Keys.Count(existing.ContainsKey);
            var summary = $"Found {Days(result.Days.Count)} in sheet {result.SheetName}, {result.FirstDate.Value.ToString("MMM d, yyyy", UnitedStates)} to {result.LastDate.Value.ToString("MMM d, yyyy", UnitedStates)}.";
            summary += alreadyHere == 0
                ? " None of them has a placement here yet."
                : $" {Days(alreadyHere)} already {(alreadyHere == 1 ? "has" : "have")} a placement here and will be kept as {(alreadyHere == 1 ? "it is" : "they are")}, even where a field is empty{KeptDates(result.Days.Keys.Where(existing.ContainsKey))}.";

            if (Names.IsEnforced)
            {
                var refused = result.Days.Where(d => d.Key >= _today() && !existing.ContainsKey(d.Key)).SelectMany(d => PlacementEligibility.WithoutRefused(d.Value, Names.Roster).Removed.Select(p => new PlacementNameLeftOut(d.Key, p))).ToArray();
                summary += LeftOutText(refused, "Will be left out by the roster");
            }

            ImportSummary = summary + " The workbook isn't changed.";
            CanConfirmImport = result.Days.Count > alreadyHere;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _importResult = null;
            ImportSummary = ex is InvalidDataException ? ex.Message : "This file couldn't be read as an Excel workbook (.xlsx).";
        }
    }

    /// <summary>": Dec 30 and Dec 31" when there are few enough to name.</summary>
    private static string KeptDates(IEnumerable<DateOnly> dates)
    {
        var names = dates.Order().Take(7).Select(d => d.ToString("MMM d", UnitedStates)).ToArray();
        return names.Length > 6 ? string.Empty : ": " + string.Join(", ", names);
    }

    // ----- Loading -----

    /// <summary>What the view on screen was loaded with.</summary>
    private IReadOnlyList<PlacementLocation>? _locationsShown;
    private PlacementRuleSet? _rulesShown;

    private async Task LoadAsync()
    {
        var generation = ++_loadGeneration;
        (_locationsShown, _rulesShown) = (_locations, _rules);
        await LoadViewAsync(generation).ConfigureAwait(true);
        ShareOpenEntries();
    }

    private async Task LoadViewAsync(int generation)
    {
        switch (Mode)
        {
            case PlacementViewMode.Day:
                await LoadDayAsync(generation).ConfigureAwait(true);
                break;
            case PlacementViewMode.Overview:
                await LoadOverviewAsync(generation).ConfigureAwait(true);
                break;
            case PlacementViewMode.Insights:
                await LoadInsightsAsync(generation).ConfigureAwait(true);
                break;
            default:
                await LoadWeekAsync(generation).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>
    /// Phase 43D1: something was typed on the old date after the move began, while the next view was being read. It is saved
    /// on its own date first and the view is read again; when it can't be saved, the old date stays on screen with it.
    /// Returns true when the caller must not go on.
    /// </summary>
    private async Task<bool> SaveTypedWhileLoadingAsync(int generation)
    {
        if (!_editors.Any(e => e.IsDirty) && _saving.CurrentCount > 0)
        {
            return false; // nothing typed, and no save of it still running
        }

        var saved = await SaveNowAsync().ConfigureAwait(true);
        if (generation != _loadGeneration)
        {
            return true;
        }

        if (saved)
        {
            await LoadAsync().ConfigureAwait(true);
        }
        else
        {
            _loadGeneration++;
            Mode = DayEditor is null ? PlacementViewMode.Week : PlacementViewMode.Day;
            Date = DayEditor?.Date ?? _editors.First(e => e.IsDirty).Date;
        }

        return true;
    }

    private async Task LoadDayAsync(int generation)
    {
        var date = Date;
        var day = await _store.LoadDayAsync(date).ConfigureAwait(true);
        var hours = await HoursAsync(date).ConfigureAwait(true);
        if (generation != _loadGeneration || await SaveTypedWhileLoadingAsync(generation).ConfigureAwait(true))
        {
            return;
        }

        // Phase 40D (Milestone F): stepping dates in Day view refills the same editor and rows instead of re-creating them.
        var editor = DayEditor;
        if (editor is not null && _editors.Count == 1 && ReferenceEquals(_editors[0], editor))
        {
            ClearViews(keep: KeepViews.Day);
            editor.MoveTo(date, hours, _today());
        }
        else
        {
            ClearViews();
            editor = new PlacementDayEditor(date, hours, _today(), OnEditorEdited, RowActions, Names);
            _editors.Add(editor);
        }

        var restored = TakeRecovered(date);
        editor.Load(ShownLocations([day], restored), Colors(), day, _rules);
        if (restored is not null)
        {
            editor.Restore(restored);
        }

        DayEditor = editor;
        HoursText = DayHoursText(hours);
        GateText = hours.GateText;
        IsParkClosed = hours.IsClosed;
        ApplyFilter();
        RefreshDaySummary();
        RefreshDuplicateWarning();
        RefreshRosterPanel();
        SchedulePreview(immediate: true);
        if (restored is not null)
        {
            await EvaluateRestoredAsync().ConfigureAwait(true);
        }

        ShowRecoveryNotice();
    }

    private void ShowRecoveryNotice()
    {
        if (_recoveryNotice is { } notice)
        {
            _recoveryNotice = null;
            SetStatus(StatusIsError && StatusMessage is { } problem ? $"{problem} {notice}" : notice, StatusIsError && HasStatusMessage);
        }
    }

    /// <summary>Phase 40C: the Day view's park line — hours (with Private buyout / Manual hours when one applies) or why they are not known.</summary>
    internal static string DayHoursText(PlacementParkDay hours) => hours switch
    {
        { IsClosed: true } => "Park closed",
        { IsOperating: true, HoursText: { } text } => hours.KindText is { } kind ? $"Park hours {text} · {kind}" : $"Park hours {text}",
        { IsOperating: true } => hours.KindText ?? "Park open · hours not set",
        _ => hours.ShortText,
    };

    private async Task LoadWeekAsync(int generation)
    {
        var monday = WeekStart;
        var days = await _store.LoadRangeAsync(monday, monday.AddDays(6)).ConfigureAwait(true);
        var hours = new PlacementParkDay[7];
        for (var i = 0; i < 7; i++)
        {
            hours[i] = await HoursAsync(monday.AddDays(i)).ConfigureAwait(true);
        }

        if (generation != _loadGeneration || await SaveTypedWhileLoadingAsync(generation).ConfigureAwait(true))
        {
            return;
        }

        var restored = Enumerable.Range(0, 7).Select(i => TakeRecovered(monday.AddDays(i))).ToArray();
        var shown = ShownLocations(days.Values, restored);
        var colors = Colors();
        var today = _today();
        // Phase 40D (Milestone F): another week (or the same one re-read) refills the seven editors already on screen; their
        // rows stay when the locations are the same, so the grid keeps its controls and only the text changes.
        var reuse = DayEditor is null && _editors.Count == 7 && WeekDays.Count > 0;
        if (reuse)
        {
            ClearViews(keep: KeepViews.Week);
        }
        else
        {
            ClearViews();
        }

        for (var i = 0; i < 7; i++)
        {
            var date = monday.AddDays(i);
            PlacementDayEditor editor;
            if (reuse)
            {
                editor = _editors[i];
                editor.MoveTo(date, hours[i], today);
            }
            else
            {
                editor = new PlacementDayEditor(date, hours[i], today, OnEditorEdited, RowActions, Names);
                _editors.Add(editor);
            }

            editor.Load(shown, colors, days.GetValueOrDefault(date) ?? PlacementDay.Empty, _rules);
            if (restored[i] is { } kept)
            {
                editor.Restore(kept);
            }
        }

        _weekLocations = shown;
        LayOutWeek();
        RefreshDuplicateWarning();
        if (restored.Any(r => r is not null))
        {
            await EvaluateRestoredAsync().ConfigureAwait(true);
        }

        ShowRecoveryNotice();
    }

    private IReadOnlyList<PlacementLocation> _weekLocations = [];

    /// <summary>
    /// Phase 40C: builds Week view's columns from the loaded dates — every date, or every date except confirmed park-closed
    /// dates with nothing placed. All seven dates stay loaded and saved either way.
    /// </summary>
    private void LayOutWeek()
    {
        var closed = _editors.Where(e => e.IsClosedAndEmpty).ToArray();
        var shownDays = _editors.Where(e => ShowClosedDays || !e.IsClosedAndEmpty).ToArray();
        if (shownDays.Length == 0)
        {
            shownDays = [.. _editors]; // a fully closed week still shows its dates
        }

        // Phase 40D polish: a hidden location is a grid row only when a shown date has names or a saved Closed tick for it;
        // one that has them only on a hidden park-closed date stays loaded (and returns with Show closed days).
        var gridRows = Enumerable.Range(0, _weekLocations.Count)
            .Where(i => !_weekLocations[i].IsHidden || shownDays.Any(d => d.Rows[i] is { HasNames: true } or { IsClosed: true }))
            .ToArray();
        if (!GridStillFits(shownDays, gridRows))
        {
            WeekDays.Clear();
            DetachWeekRows();
            foreach (var day in shownDays)
            {
                WeekDays.Add(day);
            }

            WeekColumnCount = shownDays.Length;
            foreach (var index in gridRows)
            {
                var cells = shownDays.Select(e => e.Rows[index]).ToArray();
                WeekRows.Add(new PlacementWeekRowViewModel(_weekLocations[index].Name, cells[0].ColorBrush, _weekLocations[index].IsHidden, cells));
            }

            for (var slot = 0; slot < PlacementDay.BreakerSlotLabels.Count; slot++)
            {
                WeekBreakerRows.Add(new PlacementWeekBreakerRowViewModel(PlacementDay.BreakerSlotLabels[slot], shownDays.Select(e => e.Breakers[slot]).ToArray()));
            }

            WeekLayoutsBuilt++;
        }

        var names = string.Join(", ", closed.Select(e => e.ShortDateText));
        ClosedDaysText = closed.Length == 0
            ? null
            : ShowClosedDays || shownDays.Length == _editors.Count ? $"Park closed {names}" : $"Park closed {names} — hidden";
        RefreshWeekSummary();
    }

    /// <summary>Phase 40D (Milestone F): how many times the Week grid's rows were built (tests: a week step refills instead).</summary>
    internal int WeekLayoutsBuilt { get; private set; }

    /// <summary>
    /// Phase 40D (Milestone F): the grid on screen already shows exactly these dates' editors and rows (the same objects,
    /// refilled), so nothing needs re-creating. Row heights follow their cells on their own.
    /// </summary>
    private bool GridStillFits(IReadOnlyList<PlacementDayEditor> shownDays, IReadOnlyList<int> gridRows)
    {
        if (WeekDays.Count != shownDays.Count || !WeekDays.SequenceEqual(shownDays) || WeekRows.Count != gridRows.Count
            || WeekBreakerRows.Count != PlacementDay.BreakerSlotLabels.Count)
        {
            return false;
        }

        for (var row = 0; row < WeekRows.Count; row++)
        {
            var weekRow = WeekRows[row];
            var location = _weekLocations[gridRows[row]];
            if (weekRow.Location != location.Name || weekRow.IsHiddenLocation != location.IsHidden)
            {
                return false;
            }

            for (var column = 0; column < shownDays.Count; column++)
            {
                if (!ReferenceEquals(weekRow.Cells[column], shownDays[column].Rows[gridRows[row]]))
                {
                    return false;
                }
            }
        }

        for (var slot = 0; slot < WeekBreakerRows.Count; slot++)
        {
            for (var column = 0; column < shownDays.Count; column++)
            {
                if (!ReferenceEquals(WeekBreakerRows[slot].Cells[column], shownDays[column].Breakers[slot]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Phase 40D: the rows stop following their cells before they are replaced.</summary>
    private void DetachWeekRows()
    {
        foreach (var row in WeekRows)
        {
            row.Detach();
        }

        foreach (var row in WeekBreakerRows)
        {
            row.Detach();
        }

        WeekRows.Clear();
        WeekBreakerRows.Clear();
    }

    private async Task LoadOverviewAsync(int generation)
    {
        var saved = await _store.LoadRangeAsync(DateOnly.MinValue, DateOnly.MaxValue).ConfigureAwait(true);
        if (generation != _loadGeneration || await SaveTypedWhileLoadingAsync(generation).ConfigureAwait(true))
        {
            return;
        }

        ClearViews();
        await Overview.LoadAsync(Date, saved, _locations, _rules).ConfigureAwait(true);
    }

    private async Task LoadInsightsAsync(int generation)
    {
        var saved = await _store.LoadRangeAsync(DateOnly.MinValue, DateOnly.MaxValue).ConfigureAwait(true);
        if (generation != _loadGeneration || await SaveTypedWhileLoadingAsync(generation).ConfigureAwait(true))
        {
            return;
        }

        ClearViews();
        ShowInsights(saved);
    }

    private IReadOnlyDictionary<DateOnly, PlacementDay>? _insightsSaved;

    private void ShowInsights(IReadOnlyDictionary<DateOnly, PlacementDay> saved)
    {
        _insightsSaved = saved;
        Insights.Load(saved, _locations, _rules, _roster?.Current ?? AdmissionsRoster.Empty, _roster?.Status is null or PlacementFileStatus.Missing or PlacementFileStatus.Valid);
    }

    /// <summary>Phase 40D (Milestone F): what a reload keeps on screen to refill it.</summary>
    private enum KeepViews
    {
        Nothing,
        Day,
        Week,
    }

    private void ClearViews(KeepViews keep = KeepViews.Nothing)
    {
        if (keep == KeepViews.Nothing)
        {
            _editors.Clear();
        }

        if (keep != KeepViews.Day)
        {
            DayEditor = null;
        }

        if (keep != KeepViews.Week)
        {
            WeekDays.Clear();
            DetachWeekRows();
        }

        Overview.Clear();
        Insights.Clear();
        _insightsSaved = null;
        PreviewPng = null;
        DuplicateWarning = null;
        WeekSummaryText = null;
        ClosedDaysText = null;
        GateText = null;
        DaySummaryText = null;
        RangeRow = null;
    }

    /// <summary>Visible locations, plus any hidden location one of <paramref name="days"/> has names for (spec §24A.4).</summary>
    private IReadOnlyList<PlacementLocation> ShownLocations(IEnumerable<PlacementDay> days, params PlacementDayEdit?[] restored)
    {
        var list = days.ToArray();
        return _locations.Where(l => !l.IsHidden || list.Any(d => d.For(l.Id) is { IsEmpty: false })
            || restored.Any(e => e is not null && e.Fields.Any(f => f.Field.LocationId == l.Id))).ToArray();
    }

    private async Task<PlacementParkDay> HoursAsync(DateOnly date)
    {
        var month = new DateOnly(date.Year, date.Month, 1);
        if (!_hoursByMonth.TryGetValue(month, out var map))
        {
            try
            {
                map = await _monthHours(month).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogWarning("Placement park hours could not be read ({ExceptionType}).", ex.GetType().Name);
                map = new Dictionary<DateOnly, PlacementParkDay>();
            }

            _hoursByMonth[month] = map;
        }

        return map.GetValueOrDefault(date) ?? PlacementParkDay.NotChecked;
    }

    // ----- Editing and saving -----

    private void OnEditorEdited(PlacementDayEditor editor)
    {
        _editVersion++;
        ShareOpenEntries();
        RefreshAfterChange(editor);
        ScheduleSave();
    }

    private void RefreshAfterChange(PlacementDayEditor editor)
    {
        RefreshDuplicateWarning();
        // Week's summary depends on park hours only, so typing never recomputes it.
        if (Mode != PlacementViewMode.Week && editor == DayEditor)
        {
            RefreshDaySummary();
            RefreshRosterPanel();
            SchedulePreview(immediate: false);
        }
    }

    private void RefreshDuplicateWarning()
    {
        if (DayEditor is { } day)
        {
            DuplicateWarning = day.DuplicateWarning;
            return;
        }

        var lines = _editors.Where(e => e.HasDuplicateWarning)
            .Select(e => $"{e.ShortDateText}: {e.DuplicateWarning!["Placed in two locations on the same shift: ".Length..]}")
            .ToArray();
        DuplicateWarning = lines.Length == 0 ? null : $"Placed in two locations on the same shift — {string.Join("; ", lines)}";
    }

    /// <summary>
    /// Phase 40D polish (supersedes the Phase 40C location counts): the week's dates by park operation, over all seven
    /// loaded dates whether or not closed days are hidden. Only a confirmed closure counts as closed; a private buyout or
    /// manual hours is operating; hours not checked, published or available are "not known", never closed. No
    /// "spots to fill" or missing-assignment count.
    /// </summary>
    private void RefreshWeekSummary()
    {
        WeekSummaryText = WeekOperatingSummary(_editors.Select(e => e.Hours));
    }

    internal static string? WeekOperatingSummary(IEnumerable<PlacementParkDay> week)
    {
        var days = week.ToArray();
        if (days.Length == 0)
        {
            return null;
        }

        static string Days(int count, string what) => count == 1 ? $"1 {what} day" : $"{count} {what} days";
        var operating = days.Count(d => d.IsOperating);
        var closed = days.Count(d => d.IsClosed);
        var unknown = days.Length - operating - closed;
        return string.Join(" · ", new[]
        {
            operating > 0 ? Days(operating, "operating") : null,
            closed > 0 ? Days(closed, "closed") : null,
            unknown > 0 ? (unknown == 1 ? "1 day not known" : $"{unknown} days not known") : null,
        }.Where(p => p is not null));
    }

    private void SchedulePreview(bool immediate)
    {
        _pendingPreviewDelay?.Cancel();
        var cts = new CancellationTokenSource();
        _pendingPreviewDelay = cts;
        var generation = ++_previewGeneration;
        PendingPreview = RenderPreviewAsync(generation, immediate, cts.Token);
    }

    private async Task RenderPreviewAsync(int generation, bool immediate, CancellationToken cancellationToken)
    {
        if (!immediate)
        {
            try
            {
                await _delay(DefaultPreviewDebounce, cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (DayEditor is not { } editor || !IsPreviewVisible)
        {
            PreviewPng = null;
            return;
        }

        var table = editor.Table(_locations, _rules);
        if (table.IsEmpty)
        {
            PreviewPng = null;
            return;
        }

        try
        {
            var png = await Task.Run(() => _renderPng(table), cancellationToken).ConfigureAwait(true);
            if (generation == _previewGeneration && DayEditor == editor)
            {
                PreviewPng = png;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("Placement preview could not be drawn ({ExceptionType}).", ex.GetType().Name);
        }
    }

    private void ScheduleSave()
    {
        _pendingSaveDelay?.Cancel();
        var cts = new CancellationTokenSource();
        _pendingSaveDelay = cts;
        PendingSave = SaveAfterDelayAsync(cts.Token);
    }

    private async Task SaveAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _delay(DefaultSaveDebounce, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            await SaveNowAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Cancels a pending pause and saves every edited date now. False when a save failed (entries stay on screen), or —
    /// Phase 40D (R3) — when an entry on screen isn't allowed: everything else is saved, the entry stays with its reason,
    /// and the date or view does not change until it is corrected or cleared.
    /// </summary>
    public async Task<bool> FlushAsync()
    {
        _pendingSaveDelay?.Cancel();
        _pendingSaveDelay = null;
        _unsavedReason = null;
        if (!await SaveNowAsync().ConfigureAwait(true))
        {
            _unsavedReason = (HasSaveConflict ? ConflictText() : "The placement couldn't be saved on this computer.")
                + (_recovery is null || IsEverythingKept ? string.Empty : " It couldn't be kept for next time either.");
            return false;
        }

        return !ShowHeldEntries();
    }

    /// <summary>Phase 40D (R3): says why an entry on screen isn't allowed. True when there is one.</summary>
    private bool ShowHeldEntries()
    {
        string? held = null;
        foreach (var editor in _editors.Where(e => e.HasBlockedEntries))
        {
            held ??= editor.ShowProblems();
        }

        if (held is not null)
        {
            _unsavedReason = held + " Correct or clear it.";
            SetStatus(held + " Correct or clear it to continue.", isError: true);
        }

        return held is not null;
    }

    /// <summary>
    /// True while something typed here is not saved: a failed or running save, a conflict, an entry that isn't allowed, open location changes, or
    /// entries kept from the last run that are still to be decided. An update waits for all of these.
    /// </summary>
    internal bool HasUnsavedEntries => _saving.CurrentCount == 0 || HasOpenEntries || HasUnsavedLocations;

    private bool HasOpenEntries => _recovered.Count > 0 || _editors.Any(e => e.IsDirty || e.HasFailedSave || e.Conflicts.Count > 0 || e.HasBlockedEntries);

    /// <summary>True while closing would lose something typed here: Phase 43D2A keeps entries that can't be saved for the next start, but not location changes.</summary>
    internal bool HasEntriesToLose => HasUnsavedEntries && (_saving.CurrentCount == 0 || HasUnsavedLocations || !IsKept);

    /// <summary>Whether the file for the next start holds exactly what isn't saved now.</summary>
    private bool IsKept => _recovery is not null && IsEverythingKept && Same(UnsavedEdits(isWithTyped: true), _kept);

    private bool HasUnsavedLocations => IsEditingLocations
        && (LocationEditors.Count != _locationsBefore.Count
            || LocationEditors.Zip(_locationsBefore).Any(p => p.First.Id != p.Second.Id || p.First.IsChangedFrom(p.Second)));

    /// <summary>Tells one set of entries that closing would lose from another (closing asks once per text).</summary>
    internal object? UnsavedKey => !HasEntriesToLose
        ? null
        : (_editVersion, HasUnsavedLocations ? string.Join('\n', LocationEditors.Select(e => $"{e.Id}|{e.Name}|{e.IsHidden}|{e.RuleSummary}")) : null);

    /// <summary>Closing the app found entries here that would be lost: says why, and what closing again does.</summary>
    internal void ShowCloseBlocked(string closingAgain)
    {
        SetStatus(
            (HasUnsavedLocations ? "Your changes to the locations are not saved yet. Save or cancel them." : _unsavedReason ?? "The placement is not saved yet.") + " " + closingAgain,
            isError: true);
        _isCloseWarning = true;
    }

    /// <summary>Phase 43D1: one save at a time, so moving on waits for a save already running and sees whether it worked.</summary>
    private readonly SemaphoreSlim _saving = new(1, 1);

    private bool _statusIsSaveProblem;

    /// <summary>Phase 43D1: a saved value changed after this screen read it; the two choices below are offered.</summary>
    [ObservableProperty]
    public partial bool HasSaveConflict { get; private set; }

    /// <summary>Saves each edited date's own changes (never the whole date). False when a save failed or a field is in conflict; those entries stay on screen.</summary>
    private async Task<bool> SaveNowAsync()
    {
        await _saving.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_editors.Any(e => e.IsDirty) && IsBlockedByRestore())
            {
                await KeepUnsavedAsync().ConfigureAwait(true);
                return false; // typed before the restore was interrupted: kept, and tried again once it is finished
            }

            var failed = false;
            _refusal = null;
            foreach (var editor in _editors.Where(e => e.IsDirty).ToArray())
            {
                if (!await TrySaveAsync(editor).ConfigureAwait(true))
                {
                    failed = true;
                    if (_fileIsBusy)
                    {
                        // The others would only wait for the same file; they stay unsaved and are tried next time.
                        foreach (var waiting in _editors.Where(e => e.IsDirty))
                        {
                            waiting.HasFailedSave = true;
                        }

                        break;
                    }
                }
            }

            await KeepUnsavedAsync().ConfigureAwait(true);
            HasSaveConflict = _editors.Any(e => e.Conflicts.Count > 0);
            if (failed)
            {
                SetStatus("Couldn't save the placement on this computer. Your entries are still here.", isError: true);
            }
            else if (HasSaveConflict)
            {
                SetStatus(ConflictText(), isError: true);
            }
            else if (_refusal is not null)
            {
                SetStatus(_refusal + " Not saved.", isError: true);
            }
            else if (_statusIsSaveProblem)
            {
                StatusMessage = null;
                StatusIsError = false;
            }

            if (!HasOpenEntries && !HasUnsavedLocations)
            {
                ClearCloseWarning();
            }

            _statusIsSaveProblem = failed || HasSaveConflict;
            return !_statusIsSaveProblem;
        }
        finally
        {
            _saving.Release();
            ShareOpenEntries();
            TakeInWaiting();
        }
    }

    private bool _fileIsBusy;

    /// <summary>Why the store refused an entry in the save that is running (Phase 43D4A).</summary>
    private string? _refusal;

    /// <summary>Saves one date's changes; false on a storage failure (the entries stay). Conflicts are on the editor.</summary>
    private async Task<bool> TrySaveAsync(PlacementDayEditor editor)
    {
        try
        {
            for (var tries = 1; ; tries++)
            {
                var edit = editor.PendingEdit();
                editor.IsDirty = false;
                var result = await _store.ApplyEditAsync(edit).ConfigureAwait(true);
                editor.HasFailedSave = false;
                if (editor.Accept(edit, result))
                {
                    RefreshAfterChange(editor);
                }

                if (result.Refused.Count == 0)
                {
                    return true;
                }

                // Phase 43D4A: the roster, or an open conflict about it, changed after this screen read it. The entry stays as typed, with
                // the reason, and the saved value stays in the file, exactly as for a name this screen refuses by itself.
                if (_roster is not null)
                {
                    await _roster.ReloadAsync().ConfigureAwait(true);
                    Names.Update(_roster.Current);
                }

                editor.RefreshNames();
                _refusal = editor.ShowProblems() ?? result.Refused[0].Check.Message;
                if (editor.HasBlockedEntries && !edit.IsAllOrNothing)
                {
                    return true;
                }

                if (tries == 3)
                {
                    editor.IsDirty = editor.HasFailedSave = true; // keeps changing: what is typed stays and is tried again
                    return false;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            editor.IsDirty = editor.HasFailedSave = true;
            _fileIsBusy = ex is TimeoutException;
            _logger?.LogError("Placement could not be saved ({ExceptionType}).", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>"Guest Services (1230) Open on Thu 10 was changed to A. Lopez after you opened it. Your entry, M. Hunt, isn't saved yet."</summary>
    private string ConflictText()
    {
        var all = _editors.SelectMany(e => e.Conflicts.Select(c => (Editor: e, Conflict: c))).ToArray();
        var (editor, first) = all[0];
        var field = first.Field.Kind switch
        {
            PlacementFieldKind.Breaker => $"Breaker / Float {PlacementDay.BreakerSlotLabels[first.Field.Slot]}",
            PlacementFieldKind.Closed => $"{LocationName(first.Field.LocationId)} Closed choice",
            _ => $"{LocationName(first.Field.LocationId)} {first.Field.Kind}",
        };
        var isChoice = first.Field.Kind == PlacementFieldKind.Closed;
        var saved = first.Saved.Length == 0 ? (isChoice ? "turned off" : "cleared") : isChoice ? "turned on" : $"changed to {first.Saved}";
        var entry = isChoice ? "Your choice" : first.Attempted.Length == 0 ? "Your change (cleared)" : $"Your entry, {first.Attempted},";
        var more = all.Length == 1 ? string.Empty : all.Length == 2 ? " 1 more field changed too." : $" {all.Length - 1} more fields changed too.";
        return $"{field} on {editor.ShortDateText} was {saved} after you opened it. {entry} isn't saved yet.{more}";
    }

    /// <summary>Phase 43D1: saves the entries on screen over the newer saved values the message named.</summary>
    [RelayCommand]
    private async Task KeepMyEntryAsync()
    {
        foreach (var editor in _editors.Where(e => e.Conflicts.Count > 0))
        {
            editor.KeepEntries();
        }

        if (await SaveNowAsync().ConfigureAwait(true))
        {
            await ShowNextRecoveredAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Phase 43D2A: a conflict was settled; the next date with entries kept from the last run, if any, is opened.</summary>
    private Task ShowNextRecoveredAsync() => _recovered.Count == 0 ? Task.CompletedTask : SwitchAsync(PlacementViewMode.Day, _recovered[0].Date);

    /// <summary>Phase 43D1: shows the newer saved values instead of the entries on screen.</summary>
    [RelayCommand]
    private async Task UseSavedValueAsync()
    {
        var reread = false;
        foreach (var editor in _editors.Where(e => e.Conflicts.Count > 0))
        {
            if (editor.UseSavedValues())
            {
                RefreshAfterChange(editor);
            }
            else
            {
                reread = true;
            }
        }

        if (!await SaveNowAsync().ConfigureAwait(true))
        {
            return;
        }

        if (reread)
        {
            await LoadAsync().ConfigureAwait(true);
        }

        await ShowNextRecoveredAsync().ConfigureAwait(true);
    }

    private void MoveLocation(PlacementLocationEditorViewModel? editor, int offset)
    {
        if (editor is null)
        {
            return;
        }

        var index = LocationEditors.IndexOf(editor);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= LocationEditors.Count)
        {
            return;
        }

        LocationEditors.Move(index, target);
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        StatusIsError = isError;
        _isCloseWarning = false;
    }

    /// <summary>The close warning goes as soon as nothing here is unsaved any more: it would announce a loss that can't happen.</summary>
    private void ClearCloseWarning()
    {
        if (_isCloseWarning)
        {
            StatusMessage = null;
            StatusIsError = false;
            _isCloseWarning = false;
        }
    }

    internal static DateOnly MondayOf(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    private static string WeekText(DateOnly monday)
    {
        var sunday = monday.AddDays(6);
        return monday.Month == sunday.Month
            ? $"{monday.ToString("MMM d", UnitedStates)} – {sunday.Day}, {sunday.Year}"
            : monday.Year == sunday.Year
                ? $"{monday.ToString("MMM d", UnitedStates)} – {sunday.ToString("MMM d", UnitedStates)}, {sunday.Year}"
                : $"{monday.ToString("MMM d, yyyy", UnitedStates)} – {sunday.ToString("MMM d, yyyy", UnitedStates)}";
    }

    /// <summary>" Left out by the roster: Admissions One on 3 dates (Synthetic Kim is a Team Lead)." or nothing (Phase 43D4A).</summary>
    private string LeftOutText(IReadOnlyList<PlacementNameLeftOut>? leftOut, string intro = "Left out by the roster") => leftOut is not { Count: > 0 }
        ? string.Empty
        : $" {intro}: {string.Join("; ", leftOut.GroupBy(l => PlacementCopyPlanner.Reason(l.Problem)).Select(g => (Reason: g.Key, Dates: g.Select(l => l.Date).Distinct().ToArray()))
            .Select(g => $"{LocationName(PlacementEligibility.AdmissionsOneId)} on {(g.Dates.Length == 1 ? g.Dates[0].ToString("ddd, MMM d", UnitedStates) : Days(g.Dates.Length))} ({g.Reason})"))}.";

    /// <summary>The store knew something newer about the roster than this screen, so it is read again.</summary>
    private Task ReloadRosterAsync(IReadOnlyList<PlacementNameLeftOut>? leftOut) => leftOut is { Count: > 0 } && _roster is not null ? _roster.ReloadAsync() : Task.CompletedTask;

    private static string Days(int count) => count == 1 ? "1 date" : $"{count} dates";

    private string LocationName(string id) => _locations.FirstOrDefault(l => l.Id == id)?.Name ?? id;

    private static string Lower(string reason) => reason.Length == 0 ? reason : char.ToLowerInvariant(reason[0]) + reason[1..];

    /// <summary>"Copied 3 dates into the week of December 14. 1 date already had a placement (kept). Skipped Mon 14 (park closed). Not copied: Waterpark Gate on 2 dates (…)."</summary>
    internal string CopyWeekResult(DateOnly nextMonday, IReadOnlyList<PlacementCopyPlan> plans, IReadOnlyCollection<DateOnly> saved)
    {
        var copied = plans.Where(p => saved.Contains(p.Date)).ToArray();
        var kept = plans.Count(p => !p.IsEmpty && !saved.Contains(p.Date));
        var parkClosed = plans.Where(p => p.ParkClosed).Select(p => p.Date.ToString("ddd d", UnitedStates)).ToArray();
        var parts = new List<string> { $"Copied {Days(copied.Length)} into the week of {nextMonday.ToString("MMMM d", UnitedStates)}." };
        if (kept > 0)
        {
            parts.Add($"{Days(kept)} already had a placement (kept).");
        }

        if (parkClosed.Length > 0)
        {
            parts.Add($"Skipped {string.Join(", ", parkClosed)} (park closed).");
        }

        var skippedLocations = copied.SelectMany(p => p.Skipped).Where(k => !k.IsEligibility)
            .GroupBy(k => k.LocationId)
            .Select(g => g.Count() == 1 ? $"{LocationName(g.Key)} ({Lower(g.First().Reason)})" : $"{LocationName(g.Key)} on {Days(g.Count())} (closed)")
            .ToArray();
        if (skippedLocations.Length > 0)
        {
            parts.Add($"Not copied: {string.Join("; ", skippedLocations)}.");
        }

        // Phase 40D: names left out because of who may be placed there (Admissions One, inactive roster members).
        var notAllowed = copied.SelectMany(p => p.Skipped).Where(k => k.IsEligibility)
            .GroupBy(k => (k.LocationId, k.Reason))
            .Select(g => g.Count() == 1 ? $"{LocationName(g.Key.LocationId)} ({g.Key.Reason})" : $"{LocationName(g.Key.LocationId)} on {Days(g.Count())} ({g.Key.Reason})")
            .ToArray();
        if (notAllowed.Length > 0)
        {
            parts.Add($"Left out by the roster: {string.Join("; ", notAllowed)}.");
        }

        return string.Join(" ", parts);
    }
}
