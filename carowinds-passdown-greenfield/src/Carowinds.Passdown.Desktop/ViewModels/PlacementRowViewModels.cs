using Avalonia.Media;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>Phase 40 (spec §24A.3): one location on one date — a Day view row, or a Week view cell.</summary>
public sealed partial class PlacementRowViewModel : ObservableObject
{
    private readonly Action _changed;
    private string _dateText;

    public PlacementRowViewModel(string locationId, string location, string colorHex, bool isHiddenLocation, Action changed, string dateText = "")
    {
        LocationId = locationId;
        Location = location;
        ColorHex = colorHex;
        ColorBrush = SolidColorBrush.Parse(colorHex);
        IsHiddenLocation = isHiddenLocation;
        _changed = changed;
        _dateText = dateText;
    }

    public string LocationId { get; }

    public string Location { get; }

    /// <summary>The colour as given (Phase 40D: decides whether a reloaded date can keep this row).</summary>
    internal string ColorHex { get; }

    /// <summary>
    /// Phase 40D (Milestone F): the row is reused for another date (or the same date re-read) instead of being re-created,
    /// so the screen keeps its controls. Everything that belongs to a date is replaced; nothing is reported as an edit.
    /// </summary>
    internal void Reload(string dateText, PlacementNameContext? names, bool flagsSavedEntries, PlacementAssignment? assignment)
    {
        Suppress = true;
        if (_dateText != dateText)
        {
            _dateText = dateText;
            OnPropertyChanged(nameof(OpenAutomationName));
            OnPropertyChanged(nameof(CloseAutomationName));
            OnPropertyChanged(nameof(ClosedAutomationName));
            OnPropertyChanged(nameof(ConflictAutomationName));
        }

        AttachNames(names, flagsSavedEntries);
        SavedOpen = (assignment?.Open ?? string.Empty).Trim();
        SavedClose = (assignment?.Close ?? string.Empty).Trim();
        Open = assignment?.Open ?? string.Empty;
        Close = assignment?.Close ?? string.Empty;
        IsClosed = assignment?.IsClosed ?? false;
        _openShown = _closeShown = false;
        Suppress = false;
        RefreshNames();
    }

    /// <summary>The location's colour (the same stripe the copied picture uses).</summary>
    public IBrush ColorBrush { get; }

    /// <summary>A hidden location shown only because this date has names for it.</summary>
    public bool IsHiddenLocation { get; }

    public string OpenAutomationName => $"{Location} open, {_dateText}";

    public string CloseAutomationName => $"{Location} close, {_dateText}";

    public string ClosedAutomationName => $"{Location} closed, {_dateText}";

    /// <summary>Phase 42A (UX-05): the Week cell's visible conflict label (names on a location closed that date) — words, not only amber.</summary>
    public const string ConflictLabel = "Closed · assigned";

    /// <summary>Phase 42A (UX-05): what Narrator reads for the Week cell's conflict label: the location, date and the closing reason.</summary>
    public string ConflictAutomationName => $"{Location}, {_dateText}: closed but has names assigned. {StatusText}";

    /// <summary>Spec §24A.2: the park is open (or not yet known), the location isn't closed, and a name is missing.</summary>
    [ObservableProperty]
    public partial bool IsUnfilled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNames), nameof(IsEditable), nameof(ShowsNameFields), nameof(IsConflict), nameof(StatusText), nameof(StatusAutomationName), nameof(Category),
        nameof(ConflictAutomationName))]
    public partial string Open { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNames), nameof(IsEditable), nameof(ShowsNameFields), nameof(IsConflict), nameof(StatusText), nameof(StatusAutomationName), nameof(Category),
        nameof(ConflictAutomationName))]
    public partial string Close { get; set; } = string.Empty;

    /// <summary>The date's own Closed choice, saved with the placement (the long-standing per-date Closed tick).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable), nameof(ShowsNameFields))]
    public partial bool IsClosed { get; set; }

    /// <summary>
    /// Phase 40C (spec §24A.13): names can be typed unless the date's Closed choice is set, or a rule or exception closes
    /// the location and it has no names yet (names already there stay editable so the conflict can be resolved).
    /// </summary>
    public bool IsEditable => !IsClosed && !(State.IsAutomaticallyClosed && !HasNames);

    /// <summary>Phase 40C: a closed location with no names shows a quiet dash in the Day view instead of two disabled fields.</summary>
    public bool ShowsNameFields => IsEditable || HasNames;

    public bool HasNames => !string.IsNullOrWhiteSpace(Open) || !string.IsNullOrWhiteSpace(Close);

    /// <summary>
    /// Phase 40E: at least one person in Open or Close. The word "Closed" typed into a field is a status, not a person: it
    /// keeps the field's text (and shows in the picture) but is never counted as assigned or as a conflict.
    /// </summary>
    public bool HasPeople => PlacementEligibility.Names(Open).Count > 0 || PlacementEligibility.Names(Close).Count > 0;

    /// <summary>Phase 40C: the location's status on this date (rule, exception or the date's Closed choice).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable), nameof(ShowsNameFields), nameof(IsConflict), nameof(StatusText), nameof(StatusAutomationName), nameof(Category),
        nameof(IsStatusClosed), nameof(HasDateChoice), nameof(StatusReason), nameof(ConflictAutomationName))]
    public partial PlacementLocationState State { get; set; } = Unset;

    private static readonly PlacementLocationState Unset = new(PlacementLocationStatus.Manual, PlacementStatusSource.Rule, string.Empty);

    /// <summary>Names on a location that a rule or exception closes on this date: shown, never removed silently.</summary>
    public bool IsConflict => State.IsAutomaticallyClosed && HasPeople;

    public bool IsStatusClosed => State.IsClosed && !HasNames;

    /// <summary>The date has its own Open / Closed choice for this location (Follow its rule undoes it).</summary>
    public bool HasDateChoice => State.Source is PlacementStatusSource.DateClosed or PlacementStatusSource.DateException;

    public string StatusReason => State.Reason;

    /// <summary>Phase 40C (spec §24A.13): the status column, factual and in words.</summary>
    public string StatusText => this switch
    {
        { IsConflict: true } => $"Has names, but {Lower(State.Reason)}",
        { HasPeople: true, State.IsClosed: false } => "Assigned",
        { HasNames: true, HasPeople: false, IsClosed: false } => "Closed (typed in the field)",
        { State.Status: PlacementLocationStatus.Manual } => "—",
        _ => State.Reason,
    };

    public string StatusAutomationName => StatusText == "—" ? $"{Location}: no automatic status" : $"{Location}: {StatusText}";

    /// <summary>Phase 40C: which Day filter the row belongs to.</summary>
    public PlacementDayFilter Category => this switch
    {
        { HasPeople: true, IsClosed: false } => PlacementDayFilter.Assigned,
        { HasNames: true, IsClosed: false } => PlacementDayFilter.Closed, // only "Closed" typed in
        { State.IsClosed: true } => PlacementDayFilter.Closed,
        _ => PlacementDayFilter.Unassigned,
    };

    /// <summary>Phase 40C: the section's status commands, reachable from the row's menu (a flyout can't see the page's view model).</summary>
    public PlacementRowActions? Actions { get; init; }

    /// <summary>Phase 40C: shown under the Day view's current filter (set when the filter or date changes, not while typing).</summary>
    [ObservableProperty]
    public partial bool IsShown { get; set; } = true;

    private static string Lower(string reason) => reason.Length == 0 ? reason : char.ToLowerInvariant(reason[0]) + reason[1..];

    [ObservableProperty]
    public partial bool OpenIsDuplicate { get; set; }

    [ObservableProperty]
    public partial bool CloseIsDuplicate { get; set; }

    internal bool Suppress { get; set; }

    // ----- Phase 40D: roster suggestions and who may be placed here (owner decisions R3–R6) -----

    private PlacementNameContext? _names;
    private bool _flagsSaved;
    private bool _openShown;
    private bool _closeShown;

    /// <summary>The text last saved (or loaded) for each shift: an entry that isn't allowed falls back to it when saving.</summary>
    internal string SavedOpen { get; set; } = string.Empty;

    internal string SavedClose { get; set; } = string.Empty;

    internal void AttachNames(PlacementNameContext? names, bool flagsSavedEntries)
    {
        _names = names;
        _flagsSaved = flagsSavedEntries;
    }

    public bool IsAdmissionsOne => PlacementEligibility.IsRestricted(LocationId);

    /// <summary>Admissions One: active Supervisor &amp; Above; elsewhere the active roster, then names used before.</summary>
    public IReadOnlyList<string> Suggestions => _names?.SuggestionsFor(LocationId) ?? [];

    /// <summary>A new entry here that isn't allowed (it is never saved; the saved text stays in the file).</summary>
    public bool OpenIsBlocked => IsBlocked(Open, SavedOpen);

    public bool CloseIsBlocked => IsBlocked(Close, SavedClose);

    /// <summary>Shown once the field is left (or a save is held), never while typing.</summary>
    public bool OpenShowsError => OpenIsBlocked && _openShown;

    public bool CloseShowsError => CloseIsBlocked && _closeShown;

    /// <summary>R6: an entry saved earlier that today's rule would not allow (today and later dates only).</summary>
    public bool OpenShowsWarning => IsSavedConflict(Open, SavedOpen);

    public bool CloseShowsWarning => IsSavedConflict(Close, SavedClose);

    /// <summary>What a save writes for each shift.</summary>
    internal string SavableOpen => OpenIsBlocked ? SavedOpen : (Open ?? string.Empty).Trim();

    internal string SavableClose => CloseIsBlocked ? SavedClose : (Close ?? string.Empty).Trim();

    /// <summary>One line under the row (Day) or a tooltip (Week): not allowed, saved earlier, or inactive on the roster.</summary>
    public string? NameNote
    {
        get
        {
            if (_names is null)
            {
                return null;
            }

            var notes = new List<string>();
            void Add(string? note)
            {
                if (!string.IsNullOrEmpty(note) && !notes.Contains(note))
                {
                    notes.Add(note);
                }
            }

            var open = _names.Check(LocationId, Open);
            var close = _names.Check(LocationId, Close);
            if (OpenShowsError)
            {
                Add(open.Message + " Not saved.");
            }

            if (CloseShowsError)
            {
                Add(close.Message + " Not saved.");
            }

            if (OpenShowsWarning)
            {
                Add("Saved earlier — " + open.Message);
            }

            if (CloseShowsWarning)
            {
                Add("Saved earlier — " + close.Message);
            }

            Add(open.Note);
            Add(close.Note);
            return notes.Count == 0 ? null : string.Join(" ", notes);
        }
    }

    public bool HasNameNote => NameNote is not null;

    public bool NameNoteIsError => OpenShowsError || CloseShowsError;

    public bool NameNoteIsWarning => !NameNoteIsError && (OpenShowsWarning || CloseShowsWarning);

    /// <summary>The field was left: shows why a new entry isn't allowed.</summary>
    internal void CommitOpen()
    {
        _openShown = true;
        RaiseNames();
    }

    internal void CommitClose()
    {
        _closeShown = true;
        RaiseNames();
    }

    /// <summary>A save is held for this row: shows every reason at once.</summary>
    internal void ShowProblems()
    {
        _openShown = _closeShown = true;
        RaiseNames();
    }

    /// <summary>The roster or known names changed.</summary>
    internal void RefreshNames()
    {
        if (!HoldsSuggestions)
        {
            OnPropertyChanged(nameof(Suggestions));
        }

        RaiseNames();
    }

    /// <summary>
    /// Phase 43D4: a name is being entered here, so its open suggestion list is not exchanged under the user. Whether a name may be
    /// placed is always decided with the current roster.
    /// </summary>
    internal bool HoldsSuggestions
    {
        get;
        set
        {
            if (field && !value)
            {
                OnPropertyChanged(nameof(Suggestions));
            }

            field = value;
        }
    }

    /// <summary>The first message for a held save, or null.</summary>
    internal string? BlockedMessage => !OpenIsBlocked && !CloseIsBlocked || _names is null
        ? null
        : _names.Check(LocationId, OpenIsBlocked ? Open : Close).Message;

    private bool IsBlocked(string? text, string saved) =>
        _names is { IsEnforced: true } names
        && !string.Equals((text ?? string.Empty).Trim(), saved, StringComparison.Ordinal)
        && !names.Check(LocationId, text).IsAllowed;

    private bool IsSavedConflict(string? text, string saved) =>
        _flagsSaved && _names is not null
        && string.Equals((text ?? string.Empty).Trim(), saved, StringComparison.Ordinal)
        && !_names.Check(LocationId, text).IsAllowed;

    private void RaiseNames()
    {
        OnPropertyChanged(nameof(OpenShowsError));
        OnPropertyChanged(nameof(CloseShowsError));
        OnPropertyChanged(nameof(OpenShowsWarning));
        OnPropertyChanged(nameof(CloseShowsWarning));
        OnPropertyChanged(nameof(NameNote));
        OnPropertyChanged(nameof(HasNameNote));
        OnPropertyChanged(nameof(NameNoteIsError));
        OnPropertyChanged(nameof(NameNoteIsWarning));
    }

    partial void OnOpenChanged(string value)
    {
        if (!OpenIsBlocked)
        {
            _openShown = false;
        }

        RaiseNames();
        Notify();
    }

    partial void OnCloseChanged(string value)
    {
        if (!CloseIsBlocked)
        {
            _closeShown = false;
        }

        RaiseNames();
        Notify();
    }

    partial void OnIsClosedChanged(bool value) => Notify();

    private void Notify()
    {
        if (!Suppress)
        {
            _changed();
        }
    }
}

/// <summary>Phase 40C: the status commands a row's menu offers; each takes the row as its parameter.</summary>
public sealed record PlacementRowActions(
    System.Windows.Input.ICommand OpenForDate,
    System.Windows.Input.ICommand CloseForDate,
    System.Windows.Input.ICommand FollowRuleForDate,
    System.Windows.Input.ICommand StartRange,
    System.Windows.Input.ICommand ClearNames);

/// <summary>Phase 40C (spec §24A.13): the Day view's location filter.</summary>
public enum PlacementDayFilter
{
    All,
    Assigned,
    Unassigned,
    Closed,
}

/// <summary>Phase 40 (spec §24A.3): one Breaker / Float slot (AM 1, AM 2, PM 1, PM 2).</summary>
public sealed partial class PlacementBreakerViewModel(string slot, Action changed) : ObservableObject
{
    public string Slot { get; } = slot;

    public string AutomationName => $"Breaker / Float {Slot}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameNote), nameof(HasNameNote))]
    public partial string Name { get; set; } = string.Empty;

    internal bool Suppress { get; set; }

    private PlacementNameContext? _names;

    internal void AttachNames(PlacementNameContext? names)
    {
        _names = names;
        RefreshNames();
    }

    /// <summary>Phase 40D: the active roster, then names used before (Breaker / Float takes either group).</summary>
    public IReadOnlyList<string> Suggestions => _names?.SuggestionsFor(null) ?? [];

    /// <summary>Phase 40D (R5): a quiet note for an inactive roster member; never blocks.</summary>
    public string? NameNote => _names?.Check(null, Name).Note;

    public bool HasNameNote => NameNote is not null;

    /// <summary>Phase 43D4: as <see cref="PlacementRowViewModel.HoldsSuggestions"/>.</summary>
    internal bool HoldsSuggestions
    {
        get;
        set
        {
            if (field && !value)
            {
                OnPropertyChanged(nameof(Suggestions));
            }

            field = value;
        }
    }

    internal void RefreshNames()
    {
        if (!HoldsSuggestions)
        {
            OnPropertyChanged(nameof(Suggestions));
        }

        OnPropertyChanged(nameof(NameNote));
        OnPropertyChanged(nameof(HasNameNote));
    }

    partial void OnNameChanged(string value)
    {
        if (!Suppress)
        {
            changed();
        }
    }
}

/// <summary>
/// Phase 40D: Week view row height — one line per person (a field holding "A/B" shows two lines), shared by the pinned
/// location column and the grid so they always line up, and never so short that names are cut off.
/// </summary>
public static class PlacementWeekRowHeight
{
    public const double LineHeight = 16;
    public const double Padding = 14;
    public const double Minimum = 40;
    public const double BreakerMinimum = 30;

    public static int Lines(string? text) =>
        Math.Max(1, (text ?? string.Empty).Split(['/', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length);

    public static double For(int lines, double minimum) => Math.Max(minimum, (lines * LineHeight) + Padding);
}

/// <summary>Phase 40 redesign (spec §24A.2): a Week view row — one location across the shown dates' editors.</summary>
public sealed partial class PlacementWeekRowViewModel : ObservableObject
{
    public PlacementWeekRowViewModel(string location, IBrush colorBrush, bool isHiddenLocation, IReadOnlyList<PlacementRowViewModel> cells)
    {
        Location = location;
        ColorBrush = colorBrush;
        IsHiddenLocation = isHiddenLocation;
        Cells = cells;
        foreach (var cell in cells)
        {
            cell.PropertyChanged += OnCellChanged;
        }

        Height = Measure();
    }

    public string Location { get; }

    public IBrush ColorBrush { get; }

    public bool IsHiddenLocation { get; }

    public IReadOnlyList<PlacementRowViewModel> Cells { get; }

    /// <summary>Phase 40D: grows with the most people in any one shift of this row. Phase 42A (UX-05): one line more while a
    /// cell in the row shows its "Closed · assigned" label, so the label never covers a name.</summary>
    [ObservableProperty]
    public partial double Height { get; private set; }

    /// <summary>Stops following the cells (the row is being replaced).</summary>
    internal void Detach()
    {
        foreach (var cell in Cells)
        {
            cell.PropertyChanged -= OnCellChanged;
        }
    }

    private void OnCellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlacementRowViewModel.Open) or nameof(PlacementRowViewModel.Close) or nameof(PlacementRowViewModel.IsClosed)
            or nameof(PlacementRowViewModel.IsConflict))
        {
            Height = Measure();
        }
    }

    private double Measure() => PlacementWeekRowHeight.For(
        (Cells.Count == 0 ? 1 : Cells.Max(c => Math.Max(PlacementWeekRowHeight.Lines(c.Open), PlacementWeekRowHeight.Lines(c.Close))))
            + (Cells.Any(c => c.IsConflict) ? 1 : 0),
        PlacementWeekRowHeight.Minimum);
}

/// <summary>Phase 40 redesign (spec §24A.2): a Week view Breaker / Float row — one slot across the shown dates.</summary>
public sealed partial class PlacementWeekBreakerRowViewModel : ObservableObject
{
    public PlacementWeekBreakerRowViewModel(string slot, IReadOnlyList<PlacementBreakerViewModel> cells)
    {
        Slot = slot;
        Cells = cells;
        foreach (var cell in cells)
        {
            cell.PropertyChanged += OnCellChanged;
        }

        Height = Measure();
    }

    /// <summary>"AM 1" — the section is headed "Breaker / Float".</summary>
    public string Slot { get; }

    public string Label => $"Breaker {Slot}";

    public IReadOnlyList<PlacementBreakerViewModel> Cells { get; }

    [ObservableProperty]
    public partial double Height { get; private set; }

    internal void Detach()
    {
        foreach (var cell in Cells)
        {
            cell.PropertyChanged -= OnCellChanged;
        }
    }

    private void OnCellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlacementBreakerViewModel.Name))
        {
            Height = Measure();
        }
    }

    private double Measure() => PlacementWeekRowHeight.For(
        Cells.Count == 0 ? 1 : Cells.Max(c => PlacementWeekRowHeight.Lines(c.Name)),
        PlacementWeekRowHeight.BreakerMinimum);
}

public enum PlacementViewMode
{
    Day,
    Week,
    Overview,

    /// <summary>Phase 44B2: counts of saved placements before today (<see cref="PlacementInsightsViewModel"/>).</summary>
    Insights,
}
