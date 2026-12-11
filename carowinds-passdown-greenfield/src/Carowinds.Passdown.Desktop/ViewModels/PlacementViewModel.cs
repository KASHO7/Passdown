using System.Collections.ObjectModel;
using System.Globalization;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Documents.Placement;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 40 (spec §24A; redesign approved 2026-12-10): the Admissions Placement section. Day, Week (the default) and Month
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
    private readonly Func<DateOnly, Task<IReadOnlyDictionary<DateOnly, PlacementHours>>> _monthHours;
    private readonly Func<DateOnly> _today;
    private readonly ILogger? _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<PlacementTable, byte[]> _renderPng;
    private readonly Dictionary<DateOnly, IReadOnlyDictionary<DateOnly, PlacementHours>> _hoursByMonth = [];
    private readonly List<PlacementDayEditor> _editors = [];

    private IReadOnlyList<PlacementLocation> _locations = PlacementDefaults.Locations;
    private bool _activated;
    private int _loadGeneration;
    private int _previewGeneration;
    private CancellationTokenSource? _pendingSaveDelay;
    private CancellationTokenSource? _pendingPreviewDelay;
    private string? _importPath;
    private PlacementWorkbookReadResult? _importResult;

    public PlacementViewModel(
        IPlacementStore store,
        IPlacementImageCopier? imageCopier,
        IPlacementWorkbookReader? workbookReader,
        IPlacementWorkbookPicker? workbookPicker,
        Func<DateOnly, Task<IReadOnlyDictionary<DateOnly, PlacementHours>>>? monthHours,
        Func<DateOnly> today,
        ILogger? logger = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<PlacementTable, byte[]>? renderPng = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _imageCopier = imageCopier;
        _workbookReader = workbookReader;
        _workbookPicker = workbookPicker;
        _monthHours = monthHours ?? (_ => Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementHours>>(new Dictionary<DateOnly, PlacementHours>()));
        _today = today ?? throw new ArgumentNullException(nameof(today));
        _logger = logger;
        _delay = delay ?? Task.Delay;
        _renderPng = renderPng ?? PlacementImageRenderer.RenderPng;
        Date = _today();
    }

    public static IReadOnlyList<string> WeekdayHeaders { get; } = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    // ----- View and date -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDayMode), nameof(IsWeekMode), nameof(IsMonthMode), nameof(PeriodText), nameof(PeriodBadgeText), nameof(HasPeriodBadge), nameof(TodayLabel),
        nameof(PreviousLabel), nameof(NextLabel), nameof(IsDayEditing), nameof(IsWeekEditing), nameof(IsMonthShown))]
    public partial PlacementViewMode Mode { get; private set; } = PlacementViewMode.Week;

    public bool IsDayMode => Mode == PlacementViewMode.Day;

    public bool IsWeekMode => Mode == PlacementViewMode.Week;

    public bool IsMonthMode => Mode == PlacementViewMode.Month;

    public bool IsDayEditing => IsDayMode && IsEditingPlacement;

    public bool IsWeekEditing => IsWeekMode && IsEditingPlacement;

    public bool IsMonthShown => IsMonthMode && IsEditingPlacement;

    /// <summary>The date the view is anchored on: the day, a date in the week, or a date in the month.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodText), nameof(PeriodBadgeText), nameof(HasPeriodBadge))]
    public partial DateOnly Date { get; private set; }

    public DateOnly WeekStart => MondayOf(Date);

    /// <summary>"Thursday, December 10, 2026", "Dec 7 – 13, 2026" or "December 2026".</summary>
    public string PeriodText => Mode switch
    {
        PlacementViewMode.Day => Date.ToString("dddd, MMMM d, yyyy", UnitedStates),
        PlacementViewMode.Month => Date.ToString("MMMM yyyy", UnitedStates),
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
                PlacementViewMode.Month => ((Date.Year * 12) + Date.Month - ((today.Year * 12) + today.Month)) switch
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
    public bool HasPeriodBadge => !string.Equals(PeriodBadgeText, TodayLabel, StringComparison.Ordinal);

    public string TodayLabel => Mode switch
    {
        PlacementViewMode.Day => "Today",
        PlacementViewMode.Month => "This month",
        _ => "This week",
    };

    public string PreviousLabel => Mode switch
    {
        PlacementViewMode.Day => "Previous day",
        PlacementViewMode.Month => "Previous month",
        _ => "Previous week",
    };

    public string NextLabel => Mode switch
    {
        PlacementViewMode.Day => "Next day",
        PlacementViewMode.Month => "Next month",
        _ => "Next week",
    };

    /// <summary>Names used before on this computer, for suggestions while typing.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> KnownNames { get; private set; } = [];

    // ----- Day view -----

    /// <summary>The date being edited in Day view (null in Week and Month view).</summary>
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

    // ----- Week view -----

    public ObservableCollection<PlacementDayEditor> WeekDays { get; } = [];

    public ObservableCollection<PlacementWeekRowViewModel> WeekRows { get; } = [];

    public ObservableCollection<PlacementWeekBreakerRowViewModel> WeekBreakerRows { get; } = [];

    /// <summary>"6 spots still to fill this week" / "Every open day is filled" (Week view).</summary>
    [ObservableProperty]
    public partial string? WeekSummaryText { get; private set; }

    // ----- Month view -----

    public ObservableCollection<PlacementMonthDayViewModel> MonthDays { get; } = [];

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
    [NotifyPropertyChangedFor(nameof(IsEditingPlacement), nameof(IsDayEditing), nameof(IsWeekEditing), nameof(IsMonthShown))]
    public partial bool IsEditingLocations { get; private set; }

    public bool IsEditingPlacement => !IsEditingLocations && !IsImporting;

    public ObservableCollection<PlacementLocationEditorViewModel> LocationEditors { get; } = [];

    // ----- Import -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingPlacement), nameof(IsDayEditing), nameof(IsWeekEditing), nameof(IsMonthShown))]
    public partial bool IsImporting { get; private set; }

    public bool CanImport => _workbookReader is not null && _workbookPicker is not null;

    [ObservableProperty]
    public partial string? ImportSummary { get; private set; }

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
    /// and re-reads saved hours and placement (another device's import or the Calendar's newer hours show).
    /// </summary>
    public Task ActivateAsync()
    {
        PendingLoad = ActivateCoreAsync();
        return PendingLoad;
    }

    private async Task ActivateCoreAsync()
    {
        if (!_activated)
        {
            _activated = true;
            Date = _today();
            Mode = PlacementViewMode.Week;
        }

        _hoursByMonth.Clear();
        _locations = await _store.LoadLocationsAsync().ConfigureAwait(true);
        KnownNames = await _store.LoadKnownNamesAsync().ConfigureAwait(true);
        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>The section was left: saves anything typed. False when the save failed (entries stay on screen).</summary>
    public Task<bool> DeactivateAsync() => FlushAsync();

    [RelayCommand]
    private Task ShowDayAsync() => SwitchAsync(PlacementViewMode.Day, Date);

    [RelayCommand]
    private Task ShowWeekAsync() => SwitchAsync(PlacementViewMode.Week, Date);

    [RelayCommand]
    private Task ShowMonthAsync() => SwitchAsync(PlacementViewMode.Month, Date);

    [RelayCommand]
    private Task PreviousAsync() => SwitchAsync(Mode, Step(-1));

    [RelayCommand]
    private Task NextAsync() => SwitchAsync(Mode, Step(+1));

    [RelayCommand]
    private Task TodayAsync() => SwitchAsync(Mode, _today());

    /// <summary>Week view: a date's header opens that date in Day view.</summary>
    [RelayCommand]
    private Task OpenDayAsync(PlacementDayEditor? day) => day is null ? Task.CompletedTask : SwitchAsync(PlacementViewMode.Day, day.Date);

    /// <summary>Month view: a date opens its week in Week view.</summary>
    [RelayCommand]
    private Task OpenWeekAsync(PlacementMonthDayViewModel? day) => day is null ? Task.CompletedTask : SwitchAsync(PlacementViewMode.Week, day.Date);

    private DateOnly Step(int direction) => Mode switch
    {
        PlacementViewMode.Day => Date.AddDays(direction),
        PlacementViewMode.Month => new DateOnly(Date.Year, Date.Month, 1).AddMonths(direction),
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
    }

    // ----- Planning helpers -----

    /// <summary>Day view: replaces this date's placement with the most recent earlier date that has one (spec §24A.5).</summary>
    [RelayCommand]
    private async Task CopyFromPreviousAsync()
    {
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
            SetStatus("No earlier date has a placement to copy.", isError: false);
            return;
        }

        editor.Load(ShownLocations([found.Day]), PlacementTableBuilder.ColorsFor(_locations), found.Day);
        editor.IsDirty = true;
        OnEditorEdited(editor);
        SetStatus($"Copied from {found.Date.ToString("dddd, MMMM d", UnitedStates)}. Change what's different.", isError: false);
    }

    /// <summary>Copies the shown Monday–Sunday week into the next week, only into dates with no placement (spec §24A.5).</summary>
    [RelayCommand]
    private async Task CopyWeekToNextWeekAsync()
    {
        if (!await FlushAsync().ConfigureAwait(true))
        {
            return;
        }

        var monday = WeekStart;
        var week = await _store.LoadRangeAsync(monday, monday.AddDays(6)).ConfigureAwait(true);
        if (week.Count == 0)
        {
            SetStatus("This week has no placement to copy.", isError: false);
            return;
        }

        try
        {
            var saved = await _store.SaveDaysIfEmptyAsync(week.ToDictionary(pair => pair.Key.AddDays(7), pair => pair.Value)).ConfigureAwait(true);
            var skipped = week.Count - saved.Count;
            var nextMonday = monday.AddDays(7).ToString("MMMM d", UnitedStates);
            SetStatus(
                skipped == 0
                    ? $"Copied {Days(saved.Count)} into the week of {nextMonday}."
                    : $"Copied {Days(saved.Count)} into the week of {nextMonday}. {Days(skipped)} already had a placement and {(skipped == 1 ? "was" : "were")} left as {(skipped == 1 ? "it was" : "they were")}.",
                isError: false);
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
        if (DayEditor is not { } editor)
        {
            return;
        }

        var table = editor.Table(_locations);
        if (table.IsEmpty)
        {
            SetStatus("Add a name first. There's nothing to copy for this date yet.", isError: false);
            return;
        }

        await FlushAsync().ConfigureAwait(true);
        if (_imageCopier is not { IsSupported: true } copier)
        {
            SetStatus("Copying the placement picture works on Windows.", isError: true);
            return;
        }

        try
        {
            var png = await Task.Run(() => _renderPng(table)).ConfigureAwait(true);
            await copier.CopyAsync(png).ConfigureAwait(true);
            SetStatus("Placement picture copied. Paste it into Teams.", isError: false);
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
        if (!await FlushAsync().ConfigureAwait(true))
        {
            return;
        }

        LocationEditors.Clear();
        foreach (var location in _locations)
        {
            LocationEditors.Add(new PlacementLocationEditorViewModel(location.Id, location.Name, location.IsHidden));
        }

        IsImporting = false;
        IsEditingLocations = true;
        StatusMessage = null;
    }

    [RelayCommand]
    private void AddLocation()
    {
        var id = PlacementDefaults.NewLocationId(LocationEditors.Select(e => new PlacementLocation(e.Id, e.Name)));
        LocationEditors.Add(new PlacementLocationEditorViewModel(id, "New location", isHidden: false));
    }

    [RelayCommand]
    private void MoveLocationUp(PlacementLocationEditorViewModel? editor) => MoveLocation(editor, -1);

    [RelayCommand]
    private void MoveLocationDown(PlacementLocationEditorViewModel? editor) => MoveLocation(editor, +1);

    [RelayCommand]
    private async Task SaveLocationsAsync()
    {
        var locations = LocationEditors
            .Select(e => new PlacementLocation(e.Id, string.IsNullOrWhiteSpace(e.Name) ? e.OriginalName : e.Name.Trim(), e.IsHidden))
            .Where(l => !string.IsNullOrWhiteSpace(l.Name))
            .ToArray();
        try
        {
            await _store.SaveLocationsAsync(locations).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError("Placement locations could not be saved ({ExceptionType}).", ex.GetType().Name);
            SetStatus("Couldn't save the locations on this computer. Nothing was changed.", isError: true);
            return;
        }

        _locations = locations;
        IsEditingLocations = false;
        await LoadAsync().ConfigureAwait(true);
        SetStatus("Locations saved.", isError: false);
    }

    [RelayCommand]
    private void CancelLocations()
    {
        IsEditingLocations = false;
        StatusMessage = null;
    }

    // ----- Import -----

    [RelayCommand]
    private async Task ImportAsync()
    {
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
        if (_importResult is not { HasDays: true } result)
        {
            return;
        }

        try
        {
            var saved = await _store.SaveDaysIfEmptyAsync(result.Days).ConfigureAwait(true);
            var kept = result.Days.Count - saved.Count;
            IsImporting = false;
            _importResult = null;
            KnownNames = await _store.LoadKnownNamesAsync().ConfigureAwait(true);
            await LoadAsync().ConfigureAwait(true);
            SetStatus(
                kept == 0
                    ? $"Imported {Days(saved.Count)} from sheet {result.SheetName}."
                    : $"Imported {Days(saved.Count)} from sheet {result.SheetName}. {Days(kept)} already had a placement here and {(kept == 1 ? "was" : "were")} kept.",
                isError: false);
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
        try
        {
            var result = await _workbookReader.ReadAsync(_importPath, sheet, _locations).ConfigureAwait(true);
            _importResult = result;
            ImportSheets = result.AvailableSheets;
            ImportSheet = result.SheetName;
            if (!result.HasDays)
            {
                ImportSummary = $"Sheet {result.SheetName} has no placement this app can read.";
                return;
            }

            var existing = await _store.LoadRangeAsync(result.FirstDate!.Value, result.LastDate!.Value).ConfigureAwait(true);
            var alreadyHere = result.Days.Keys.Count(existing.ContainsKey);
            var summary = $"Found {Days(result.Days.Count)} in sheet {result.SheetName}, {result.FirstDate.Value.ToString("MMM d, yyyy", UnitedStates)} to {result.LastDate.Value.ToString("MMM d, yyyy", UnitedStates)}.";
            summary += alreadyHere == 0
                ? " None of them has a placement here yet."
                : $" {Days(alreadyHere)} already {(alreadyHere == 1 ? "has" : "have")} a placement here and will be kept as {(alreadyHere == 1 ? "it is" : "they are")}.";
            if (result.UnmatchedColumns.Count > 0)
            {
                summary += $" Columns not imported: {string.Join(", ", result.UnmatchedColumns)}.";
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

    // ----- Loading -----

    private async Task LoadAsync()
    {
        var generation = ++_loadGeneration;
        switch (Mode)
        {
            case PlacementViewMode.Day:
                await LoadDayAsync(generation).ConfigureAwait(true);
                break;
            case PlacementViewMode.Month:
                await LoadMonthAsync(generation).ConfigureAwait(true);
                break;
            default:
                await LoadWeekAsync(generation).ConfigureAwait(true);
                break;
        }
    }

    private async Task LoadDayAsync(int generation)
    {
        var date = Date;
        var day = await _store.LoadDayAsync(date).ConfigureAwait(true);
        var hours = await HoursAsync(date).ConfigureAwait(true);
        if (generation != _loadGeneration)
        {
            return;
        }

        ClearViews();
        var editor = new PlacementDayEditor(date, hours, _today(), OnEditorEdited);
        editor.Load(ShownLocations([day]), PlacementTableBuilder.ColorsFor(_locations), day);
        _editors.Add(editor);
        DayEditor = editor;
        HoursText = hours switch
        {
            { IsClosed: true } => "Park closed",
            { HoursText: { } text } => $"Park hours {text}",
            _ => "Hours not checked yet",
        };
        GateText = string.Join(" · ", new[] { Gate("Avenue", hours.AvenueText), Gate("North Gate", hours.NorthGateText) }.Where(g => g is not null));
        IsParkClosed = hours.IsClosed;
        RefreshDuplicateWarning();
        SchedulePreview(immediate: true);

        static string? Gate(string name, string? time) => string.IsNullOrWhiteSpace(time) ? null : $"{name} {time}";
    }

    private async Task LoadWeekAsync(int generation)
    {
        var monday = WeekStart;
        var days = await _store.LoadRangeAsync(monday, monday.AddDays(6)).ConfigureAwait(true);
        var hours = new PlacementHours[7];
        for (var i = 0; i < 7; i++)
        {
            hours[i] = await HoursAsync(monday.AddDays(i)).ConfigureAwait(true);
        }

        if (generation != _loadGeneration)
        {
            return;
        }

        ClearViews();
        var shown = ShownLocations(days.Values);
        var colors = PlacementTableBuilder.ColorsFor(_locations);
        var today = _today();
        for (var i = 0; i < 7; i++)
        {
            var date = monday.AddDays(i);
            var editor = new PlacementDayEditor(date, hours[i], today, OnEditorEdited);
            editor.Load(shown, colors, days.GetValueOrDefault(date) ?? PlacementDay.Empty);
            _editors.Add(editor);
            WeekDays.Add(editor);
        }

        for (var row = 0; row < shown.Count; row++)
        {
            var cells = _editors.Select(e => e.Rows[row]).ToArray();
            WeekRows.Add(new PlacementWeekRowViewModel(shown[row].Name, cells[0].ColorBrush, shown[row].IsHidden, cells));
        }

        for (var slot = 0; slot < PlacementDay.BreakerSlotLabels.Count; slot++)
        {
            WeekBreakerRows.Add(new PlacementWeekBreakerRowViewModel(PlacementDay.BreakerSlotLabels[slot], _editors.Select(e => e.Breakers[slot]).ToArray()));
        }

        RefreshDuplicateWarning();
        RefreshWeekSummary();
    }

    private async Task LoadMonthAsync(int generation)
    {
        var first = new DateOnly(Date.Year, Date.Month, 1);
        var gridStart = MondayOf(first);
        var last = first.AddMonths(1).AddDays(-1);
        var gridEnd = MondayOf(last).AddDays(6);
        var days = await _store.LoadRangeAsync(gridStart, gridEnd).ConfigureAwait(true);
        var hours = new Dictionary<DateOnly, PlacementHours>();
        for (var date = gridStart; date <= gridEnd; date = date.AddDays(1))
        {
            hours[date] = await HoursAsync(date).ConfigureAwait(true);
        }

        if (generation != _loadGeneration)
        {
            return;
        }

        ClearViews();
        var today = _today();
        var visible = _locations.Where(l => !l.IsHidden).ToArray();
        for (var date = gridStart; date <= gridEnd; date = date.AddDays(1))
        {
            var (status, text) = MonthStatus(hours[date], days.GetValueOrDefault(date), visible);
            MonthDays.Add(new PlacementMonthDayViewModel(date, date.Month == first.Month, date == today, hours[date], text, status));
        }
    }

    /// <summary>Spec §24A.2: complete, partly filled (how many spots are left) or not started; nothing on a park-closed date.</summary>
    internal static (PlacementMonthStatus Status, string Text) MonthStatus(PlacementHours hours, PlacementDay? day, IReadOnlyList<PlacementLocation> visible)
    {
        if (day is null || day.IsEmpty)
        {
            return hours.IsClosed ? (PlacementMonthStatus.None, string.Empty) : (PlacementMonthStatus.NotStarted, "Not started");
        }

        if (hours.IsClosed)
        {
            return (PlacementMonthStatus.Complete, "Planned");
        }

        var left = visible.Count(location => day.For(location.Id) is not { } a || (!a.IsClosed && (a.Open.Trim().Length == 0 || a.Close.Trim().Length == 0)));
        return left == 0
            ? (PlacementMonthStatus.Complete, "All set")
            : (PlacementMonthStatus.Partial, left == 1 ? "1 spot to fill" : $"{left} spots to fill");
    }

    private void ClearViews()
    {
        _editors.Clear();
        DayEditor = null;
        WeekDays.Clear();
        WeekRows.Clear();
        WeekBreakerRows.Clear();
        MonthDays.Clear();
        PreviewPng = null;
        DuplicateWarning = null;
        WeekSummaryText = null;
        GateText = null;
    }

    /// <summary>Visible locations, plus any hidden location one of <paramref name="days"/> has names for (spec §24A.4).</summary>
    private IReadOnlyList<PlacementLocation> ShownLocations(IEnumerable<PlacementDay> days)
    {
        var list = days.ToArray();
        return _locations.Where(l => !l.IsHidden || list.Any(d => d.For(l.Id) is { IsEmpty: false })).ToArray();
    }

    private async Task<PlacementHours> HoursAsync(DateOnly date)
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
                map = new Dictionary<DateOnly, PlacementHours>();
            }

            _hoursByMonth[month] = map;
        }

        return map.GetValueOrDefault(date) ?? PlacementHours.Unknown;
    }

    // ----- Editing and saving -----

    private void OnEditorEdited(PlacementDayEditor editor)
    {
        RefreshDuplicateWarning();
        if (Mode == PlacementViewMode.Week)
        {
            RefreshWeekSummary();
        }
        else if (editor == DayEditor)
        {
            SchedulePreview(immediate: false);
        }

        ScheduleSave();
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

    private void RefreshWeekSummary()
    {
        var left = _editors.Sum(e => e.UnfilledCount);
        WeekSummaryText = left switch
        {
            0 => "Every open day is filled.",
            1 => "1 spot still to fill this week.",
            _ => $"{left} spots still to fill this week.",
        };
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

        if (DayEditor is not { } editor)
        {
            return;
        }

        var table = editor.Table(_locations);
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

    /// <summary>Cancels a pending pause and saves every edited date now. False when a save failed (entries stay on screen).</summary>
    public async Task<bool> FlushAsync()
    {
        _pendingSaveDelay?.Cancel();
        _pendingSaveDelay = null;
        return await SaveNowAsync().ConfigureAwait(true);
    }

    private async Task<bool> SaveNowAsync()
    {
        var ok = true;
        foreach (var editor in _editors.Where(e => e.IsDirty).ToArray())
        {
            var day = editor.CurrentDay();
            editor.IsDirty = false;
            try
            {
                await _store.SaveDayAsync(editor.Date, day).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                editor.IsDirty = true;
                ok = false;
                _logger?.LogError("Placement could not be saved ({ExceptionType}).", ex.GetType().Name);
            }
        }

        if (!ok)
        {
            SetStatus("Couldn't save the placement on this computer. Your entries are still here.", isError: true);
        }

        return ok;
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

    private static string Days(int count) => count == 1 ? "1 date" : $"{count} dates";
}
