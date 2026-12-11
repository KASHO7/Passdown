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
/// Phase 40 (spec §24A): the Admissions Placement overlay, opened from Associate Passdown → Actions. It has its own date
/// (any past, today or future date) and never changes the Passdown date, retrieves online data or saves the passdown
/// draft. Each date's placement is saved on this computer (debounced; flushed on date change, copy and close) through
/// <see cref="IPlacementStore"/>. Park hours come from saved official data only. Names are never logged.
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
    private readonly Func<DateOnly, Task<PlacementHours>> _hoursLookup;
    private readonly Func<DateOnly> _today;
    private readonly ILogger? _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<PlacementTable, byte[]> _renderPng;
    private readonly Dictionary<DateOnly, PlacementHours> _hoursCache = [];

    private IReadOnlyList<PlacementLocation> _locations = PlacementDefaults.Locations;
    private PlacementHours _hours = PlacementHours.Unknown;
    private bool _dirty;
    private bool _isLoading;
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
        Func<DateOnly, Task<PlacementHours>>? hoursLookup,
        Func<DateOnly> today,
        ILogger? logger = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<PlacementTable, byte[]>? renderPng = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _imageCopier = imageCopier;
        _workbookReader = workbookReader;
        _workbookPicker = workbookPicker;
        _hoursLookup = hoursLookup ?? (_ => Task.FromResult(PlacementHours.Unknown));
        _today = today ?? throw new ArgumentNullException(nameof(today));
        _logger = logger;
        _delay = delay ?? Task.Delay;
        _renderPng = renderPng ?? PlacementImageRenderer.RenderPng;
    }

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DateText), nameof(DateBadgeText), nameof(IsToday))]
    public partial DateOnly Date { get; private set; }

    public string DateText => Date.ToString("dddd, MMMM d, yyyy", UnitedStates);

    public bool IsToday => Date == _today();

    /// <summary>"Today", "Tomorrow", "Yesterday", "Planned ahead" or "Past date" (text, never colour alone).</summary>
    public string DateBadgeText
    {
        get
        {
            var today = _today();
            return (Date.DayNumber - today.DayNumber) switch
            {
                0 => "Today",
                1 => "Tomorrow",
                -1 => "Yesterday",
                > 1 => "Planned ahead",
                _ => "Past date",
            };
        }
    }

    [ObservableProperty]
    public partial string HoursText { get; private set; } = "Hours not checked yet";

    [ObservableProperty]
    public partial bool IsParkClosed { get; private set; }

    public ObservableCollection<PlacementRowViewModel> Rows { get; } = [];

    public ObservableCollection<PlacementBreakerViewModel> Breakers { get; } = [];

    /// <summary>Names used before on this computer, for suggestions while typing.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> KnownNames { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDuplicateWarning))]
    public partial string? DuplicateWarning { get; private set; }

    public bool HasDuplicateWarning => !string.IsNullOrEmpty(DuplicateWarning);

    /// <summary>The picture Copy Image will place on the clipboard (null while the date has no placement).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview), nameof(ShowEmptyPreview))]
    public partial byte[]? PreviewPng { get; private set; }

    public bool HasPreview => PreviewPng is not null;

    public bool ShowEmptyPreview => PreviewPng is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string? StatusMessage { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    public bool HasStatusMessage => !string.IsNullOrEmpty(StatusMessage);

    // ----- Edit locations -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingPlacement))]
    public partial bool IsEditingLocations { get; private set; }

    public bool IsEditingPlacement => !IsEditingLocations && !IsImporting;

    public ObservableCollection<PlacementLocationEditorViewModel> LocationEditors { get; } = [];

    // ----- Import -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingPlacement))]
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

    /// <summary>Opens the editor on <paramref name="date"/> (the date open in Associate Passdown).</summary>
    public async Task OpenAsync(DateOnly date)
    {
        _locations = await _store.LoadLocationsAsync().ConfigureAwait(true);
        KnownNames = await _store.LoadKnownNamesAsync().ConfigureAwait(true);
        IsEditingLocations = false;
        IsImporting = false;
        StatusMessage = null;
        StatusIsError = false;
        await LoadDateAsync(date).ConfigureAwait(true);
        IsOpen = true;
    }

    [RelayCommand]
    private async Task CloseAsync()
    {
        await FlushAsync().ConfigureAwait(true);
        IsOpen = false;
        IsEditingLocations = false;
        IsImporting = false;
    }

    [RelayCommand]
    private Task PreviousDayAsync() => MoveToAsync(Date.AddDays(-1));

    [RelayCommand]
    private Task NextDayAsync() => MoveToAsync(Date.AddDays(1));

    [RelayCommand]
    private Task TodayAsync() => MoveToAsync(_today());

    /// <summary>Replaces this date's placement with the most recent earlier date that has one (spec §24A.5).</summary>
    [RelayCommand]
    private async Task CopyFromPreviousAsync()
    {
        var date = Date;
        var previous = await _store.LoadMostRecentBeforeAsync(date).ConfigureAwait(true);
        if (Date != date)
        {
            return;
        }

        if (previous is not { } found)
        {
            SetStatus("No earlier date has a placement to copy.", isError: false);
            return;
        }

        _isLoading = true;
        try
        {
            BuildRows(found.Day);
            ApplyDay(found.Day);
        }
        finally
        {
            _isLoading = false;
        }

        OnEdited();
        SetStatus($"Copied from {found.Date.ToString("dddd, MMMM d", UnitedStates)}. Change what's different.", isError: false);
    }

    /// <summary>Copies this Monday–Sunday week into the next week, only into dates with no placement (spec §24A.5).</summary>
    [RelayCommand]
    private async Task CopyWeekToNextWeekAsync()
    {
        if (!await FlushAsync().ConfigureAwait(true))
        {
            return;
        }

        var monday = Date.AddDays(-(((int)Date.DayOfWeek + 6) % 7));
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

    [RelayCommand]
    private async Task CopyImageAsync()
    {
        var table = CurrentTable();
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
        await FlushAsync().ConfigureAwait(true);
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
        await LoadDateAsync(Date).ConfigureAwait(true);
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

        await FlushAsync().ConfigureAwait(true);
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
            await LoadDateAsync(Date).ConfigureAwait(true);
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

    // ----- Date loading, editing and saving -----

    private async Task MoveToAsync(DateOnly date)
    {
        if (date == Date && IsOpen)
        {
            return;
        }

        await FlushAsync().ConfigureAwait(true);
        StatusMessage = null;
        await LoadDateAsync(date).ConfigureAwait(true);
    }

    private async Task LoadDateAsync(DateOnly date)
    {
        var generation = ++_loadGeneration;
        var day = await _store.LoadDayAsync(date).ConfigureAwait(true);
        var hours = await LookupHoursAsync(date).ConfigureAwait(true);
        if (generation != _loadGeneration)
        {
            return;
        }

        Date = date;
        _hours = hours;
        HoursText = hours switch
        {
            { IsClosed: true } => "Park closed",
            { HoursText: { } text } => $"Park hours {text}",
            _ => "Hours not checked yet",
        };
        IsParkClosed = hours.IsClosed;
        _isLoading = true;
        try
        {
            BuildRows(day);
            ApplyDay(day);
        }
        finally
        {
            _isLoading = false;
        }

        _dirty = false;
        RefreshDuplicates();
        SchedulePreview(immediate: true);
    }

    private async Task<PlacementHours> LookupHoursAsync(DateOnly date)
    {
        if (_hoursCache.TryGetValue(date, out var cached))
        {
            return cached;
        }

        try
        {
            var hours = await _hoursLookup(date).ConfigureAwait(true);
            _hoursCache[date] = hours;
            return hours;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning("Placement park hours could not be read ({ExceptionType}).", ex.GetType().Name);
            return PlacementHours.Unknown;
        }
    }

    /// <summary>Visible locations, plus any hidden location this date has names for.</summary>
    private void BuildRows(PlacementDay day)
    {
        Rows.Clear();
        var colors = PlacementTableBuilder.ColorsFor(_locations);
        foreach (var location in _locations)
        {
            if (location.IsHidden && day.For(location.Id) is not { IsEmpty: false })
            {
                continue;
            }

            Rows.Add(new PlacementRowViewModel(location.Id, location.Name, colors[location.Id], location.IsHidden, OnEdited));
        }

        if (Breakers.Count == 0)
        {
            foreach (var slot in PlacementDay.BreakerSlotLabels)
            {
                Breakers.Add(new PlacementBreakerViewModel(slot, OnEdited));
            }
        }
    }

    private void ApplyDay(PlacementDay day)
    {
        foreach (var row in Rows)
        {
            var assignment = day.For(row.LocationId);
            row.Suppress = true;
            row.Open = assignment?.Open ?? string.Empty;
            row.Close = assignment?.Close ?? string.Empty;
            row.IsClosed = assignment?.IsClosed ?? false;
            row.Suppress = false;
        }

        for (var i = 0; i < Breakers.Count; i++)
        {
            Breakers[i].Suppress = true;
            Breakers[i].Name = i < day.Breakers.Count ? day.Breakers[i] : string.Empty;
            Breakers[i].Suppress = false;
        }
    }

    internal PlacementDay CurrentDay()
    {
        var rows = Rows.Select(r => new PlacementAssignment(r.LocationId, (r.Open ?? string.Empty).Trim(), (r.Close ?? string.Empty).Trim(), r.IsClosed));

        // A hidden location with nothing left keeps nothing; a location not shown keeps nothing either.
        return new PlacementDay(rows.ToArray(), Breakers.Select(b => b.Name ?? string.Empty).ToArray());
    }

    internal PlacementTable CurrentTable() => PlacementTableBuilder.Build(Date, _hours.IsClosed ? "Park closed" : _hours.HoursText, _locations, CurrentDay());

    private void OnEdited()
    {
        if (_isLoading)
        {
            return;
        }

        _dirty = true;
        RefreshDuplicates();
        SchedulePreview(immediate: false);
        ScheduleSave();
    }

    /// <summary>Same name on one shift in two locations (spec §24A.3). "A/B" counts as two people; Closed rows don't count.</summary>
    private void RefreshDuplicates()
    {
        var open = Count(Rows.Where(r => !r.IsClosed).Select(r => r.Open));
        var close = Count(Rows.Where(r => !r.IsClosed).Select(r => r.Close));
        var duplicates = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Rows)
        {
            row.OpenIsDuplicate = !row.IsClosed && Names(row.Open).Any(n => open[n] > 1);
            row.CloseIsDuplicate = !row.IsClosed && Names(row.Close).Any(n => close[n] > 1);
        }

        duplicates.UnionWith(open.Where(p => p.Value > 1).Select(p => p.Key));
        duplicates.UnionWith(close.Where(p => p.Value > 1).Select(p => p.Key));
        DuplicateWarning = duplicates.Count == 0 ? null : $"Placed in two locations on the same shift: {string.Join(", ", duplicates)}";

        static Dictionary<string, int> Count(IEnumerable<string> cells)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in cells.SelectMany(Names))
            {
                counts[name] = counts.GetValueOrDefault(name) + 1;
            }

            return counts;
        }
    }

    private static IEnumerable<string> Names(string? cell) =>
        (cell ?? string.Empty).Split(['/', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(n => n.Length > 1 && !n.Equals("Closed", StringComparison.OrdinalIgnoreCase));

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

        var table = CurrentTable();
        if (table.IsEmpty)
        {
            PreviewPng = null;
            return;
        }

        try
        {
            var png = await Task.Run(() => _renderPng(table), cancellationToken).ConfigureAwait(true);
            if (generation == _previewGeneration)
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

    /// <summary>Cancels a pending debounce and saves now. False when the save failed (the text stays on screen).</summary>
    internal async Task<bool> FlushAsync()
    {
        _pendingSaveDelay?.Cancel();
        _pendingSaveDelay = null;
        return await SaveNowAsync().ConfigureAwait(true);
    }

    private async Task<bool> SaveNowAsync()
    {
        if (!_dirty)
        {
            return true;
        }

        var date = Date;
        var day = CurrentDay();
        _dirty = false;
        try
        {
            await _store.SaveDayAsync(date, day).ConfigureAwait(true);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (Date == date)
            {
                _dirty = true;
            }

            _logger?.LogError("Placement could not be saved ({ExceptionType}).", ex.GetType().Name);
            SetStatus("Couldn't save the placement on this computer. Your entries are still here.", isError: true);
            return false;
        }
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

    private static string Days(int count) => count == 1 ? "1 date" : $"{count} dates";
}
