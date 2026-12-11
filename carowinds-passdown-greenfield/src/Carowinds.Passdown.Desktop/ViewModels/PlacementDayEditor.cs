using System.Collections.ObjectModel;
using System.Globalization;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Documents.Placement;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 40 redesign (spec §24A.2–§24A.3): one date's editable placement — its location rows, Breaker / Float slots,
/// same-shift duplicate flags and unfilled marks. Day view binds one editor; Week view lines up seven, one per column, so
/// both views edit through exactly the same rows. It owns no I/O: <see cref="PlacementViewModel"/> loads and saves it.
/// </summary>
public sealed partial class PlacementDayEditor : ObservableObject
{
    private static readonly CultureInfo UnitedStates = CultureInfo.GetCultureInfo("en-US");

    private readonly Action<PlacementDayEditor> _edited;
    private bool _isLoading;
    private PlacementRuleSet _rules = PlacementRuleSet.Defaults;
    private readonly PlacementRowActions? _actions;
    private readonly PlacementNameContext? _names;

    public PlacementDayEditor(DateOnly date, PlacementParkDay hours, DateOnly today, Action<PlacementDayEditor> edited, PlacementRowActions? actions = null, PlacementNameContext? names = null)
    {
        _actions = actions;
        _names = names;
        Date = date;
        Hours = hours;
        IsToday = date == today;
        _edited = edited;
        foreach (var slot in PlacementDay.BreakerSlotLabels)
        {
            var breaker = new PlacementBreakerViewModel(slot, OnEdited);
            breaker.AttachNames(names);
            Breakers.Add(breaker);
        }
    }

    public DateOnly Date { get; private set; }

    public PlacementParkDay Hours { get; private set; }

    public bool IsToday { get; private set; }

    /// <summary>
    /// Phase 40D (Milestone F): this editor now shows another date (or the same date re-read); <see cref="Load"/> follows.
    /// Week and Day keep their editors and rows instead of re-creating them, so the screen is refilled, not rebuilt.
    /// </summary>
    internal void MoveTo(DateOnly date, PlacementParkDay hours, DateOnly today)
    {
        var dateChanged = Date != date;
        var hoursChanged = !Equals(Hours, hours);
        Date = date;
        Hours = hours;
        IsToday = date == today;
        if (dateChanged)
        {
            OnPropertyChanged(nameof(Date));
            OnPropertyChanged(nameof(ShortDateText));
            OnPropertyChanged(nameof(DateText));
        }

        if (dateChanged || hoursChanged)
        {
            OnPropertyChanged(nameof(Hours));
            OnPropertyChanged(nameof(IsParkClosed));
            OnPropertyChanged(nameof(HoursShortText));
            OnPropertyChanged(nameof(HeaderAutomationName));
        }

        OnPropertyChanged(nameof(IsToday));
    }

    public bool IsParkClosed => Hours.IsClosed;

    /// <summary>Phase 40C: a confirmed park-closed date with nothing placed (Week view may hide it). Set when loaded.</summary>
    public bool IsClosedAndEmpty { get; private set; }

    /// <summary>"Thu 10" — a Week view column header.</summary>
    public string ShortDateText => Date.ToString("ddd d", UnitedStates);

    public string DateText => Date.ToString("dddd, MMMM d, yyyy", UnitedStates);

    public string HoursShortText => Hours.ShortText;

    public string HeaderAutomationName => $"{DateText}, {HoursShortText}. Open in Day view";

    public ObservableCollection<PlacementRowViewModel> Rows { get; } = [];

    public ObservableCollection<PlacementBreakerViewModel> Breakers { get; } = [];

    /// <summary>True when there are typed changes not yet saved.</summary>
    public bool IsDirty { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDuplicateWarning))]
    public partial string? DuplicateWarning { get; private set; }

    public bool HasDuplicateWarning => !string.IsNullOrEmpty(DuplicateWarning);

    /// <summary>Lays out one row per location in <paramref name="shown"/> and fills them from <paramref name="day"/>.</summary>
    internal void Load(IReadOnlyList<PlacementLocation> shown, IReadOnlyDictionary<string, string> colors, PlacementDay day, PlacementRuleSet? rules = null)
    {
        _rules = rules ?? _rules;
        _isLoading = true;
        try
        {
            if (CanKeepRows(shown, colors))
            {
                // Phase 40D (Milestone F): same locations in the same order — refill the rows the screen already shows.
                var flags = _names?.FlagsSavedEntriesOn(Date) ?? false;
                foreach (var row in Rows)
                {
                    row.Reload(DateText, _names, flags, day.For(row.LocationId));
                }
            }
            else
            {
                LoadRows(shown, colors, day);
            }

            for (var i = 0; i < Breakers.Count; i++)
            {
                Breakers[i].Suppress = true;
                Breakers[i].Name = i < day.Breakers.Count ? day.Breakers[i] : string.Empty;
                Breakers[i].Suppress = false;
            }
        }
        finally
        {
            _isLoading = false;
        }

        IsDirty = false;
        IsClosedAndEmpty = Hours.IsClosed && !day.Assignments.Any(a => a.HasNames) && day.Breakers.All(string.IsNullOrWhiteSpace);
        Refresh();
    }

    private bool CanKeepRows(IReadOnlyList<PlacementLocation> shown, IReadOnlyDictionary<string, string> colors)
    {
        if (Rows.Count == 0 || Rows.Count != shown.Count)
        {
            return false;
        }

        for (var i = 0; i < shown.Count; i++)
        {
            var row = Rows[i];
            var location = shown[i];
            if (row.LocationId != location.Id || row.Location != location.Name || row.IsHiddenLocation != location.IsHidden
                || row.ColorHex != colors[location.Id])
            {
                return false;
            }
        }

        return true;
    }

    private void LoadRows(IReadOnlyList<PlacementLocation> shown, IReadOnlyDictionary<string, string> colors, PlacementDay day)
    {
        {
            Rows.Clear();
            foreach (var location in shown)
            {
                var assignment = day.For(location.Id);
                var row = new PlacementRowViewModel(location.Id, location.Name, colors[location.Id], location.IsHidden, OnEdited, DateText)
                {
                    Suppress = true,
                    Actions = _actions,
                };
                row.AttachNames(_names, _names?.FlagsSavedEntriesOn(Date) ?? false);
                row.SavedOpen = (assignment?.Open ?? string.Empty).Trim();
                row.SavedClose = (assignment?.Close ?? string.Empty).Trim();
                row.Open = assignment?.Open ?? string.Empty;
                row.Close = assignment?.Close ?? string.Empty;
                row.IsClosed = assignment?.IsClosed ?? false;
                row.Suppress = false;
                Rows.Add(row);
            }
        }
    }

    /// <summary>
    /// The placement as typed (trimmed). Locations not shown keep nothing. Phase 40D (R3): a new Admissions One entry that
    /// isn't allowed is left out — the field's saved text is kept — so it is never saved or put in the picture.
    /// </summary>
    internal PlacementDay CurrentDay() => new(
        Rows.Select(r => new PlacementAssignment(r.LocationId, r.SavableOpen, r.SavableClose, r.IsClosed)).ToArray(),
        Breakers.Select(b => b.Name ?? string.Empty).ToArray());

    /// <summary>Phase 40D: an entry on screen that isn't allowed and so is not saved.</summary>
    internal bool HasBlockedEntries => Rows.Any(r => r.OpenIsBlocked || r.CloseIsBlocked);

    /// <summary>Phase 40D: shows every held entry's reason; returns the first message.</summary>
    internal string? ShowProblems()
    {
        string? first = null;
        foreach (var row in Rows.Where(r => r.OpenIsBlocked || r.CloseIsBlocked))
        {
            row.ShowProblems();
            first ??= row.BlockedMessage;
        }

        return first;
    }

    /// <summary>Phase 40D: <paramref name="day"/> was saved — it becomes each row's saved text.</summary>
    internal void MarkSaved(PlacementDay day)
    {
        foreach (var row in Rows)
        {
            var saved = day.For(row.LocationId);
            row.SavedOpen = saved?.Open ?? string.Empty;
            row.SavedClose = saved?.Close ?? string.Empty;
            row.RefreshNames();
        }
    }

    /// <summary>Phase 40D: the roster or known names changed.</summary>
    internal void RefreshNames()
    {
        foreach (var row in Rows)
        {
            row.AttachNames(_names, _names?.FlagsSavedEntriesOn(Date) ?? false);
            row.RefreshNames();
        }

        foreach (var breaker in Breakers)
        {
            breaker.RefreshNames();
        }
    }

    /// <summary>Phase 40C: the rules changed (an exception was added or removed): re-evaluates every row's status.</summary>
    internal void ApplyRules(PlacementRuleSet rules)
    {
        _rules = rules;
        Refresh();
    }

    /// <summary>Phase 40C: the row's status ignoring this date's own choices (used to decide whether "Open" needs an exception).</summary>
    internal PlacementLocationState StateWithoutDateChoices(PlacementRowViewModel row) =>
        PlacementLocationRuleEvaluator.Evaluate(
            row.LocationId,
            Date,
            Hours,
            _rules with { Exceptions = _rules.Exceptions.Where(e => !(e.LocationId == row.LocationId && e.IsSingleDate && e.From == Date)).ToArray() });

    /// <summary>"4 assigned · 1 closed · 3 open by rule" — factual counts only, zero parts left out (spec §24A.13).</summary>
    internal string SummaryText
    {
        get
        {
            var assigned = Rows.Count(r => r.Category == PlacementDayFilter.Assigned);
            var closed = Rows.Count(r => r.Category == PlacementDayFilter.Closed);
            var openByRule = Rows.Count(r => !r.HasNames && r.State.IsOpenByRule);
            var parts = new List<string>();
            if (assigned > 0)
            {
                parts.Add($"{assigned} assigned");
            }

            if (closed > 0)
            {
                parts.Add($"{closed} closed");
            }

            if (openByRule > 0)
            {
                parts.Add($"{openByRule} open by rule");
            }

            return parts.Count == 0 ? "Nothing placed yet" : string.Join(" · ", parts);
        }
    }

    internal PlacementTable Table(IReadOnlyList<PlacementLocation> locations, PlacementRuleSet rules) =>
        PlacementTableBuilder.Build(Date, Hours, locations, CurrentDay(), rules);

    /// <summary>Spec §24A.2: on a date the park is open (or not yet known), a shown (not hidden) location not closed and missing a name is unfilled.</summary>
    internal int UnfilledCount => Hours.IsClosed ? 0 : Rows.Count(r => r.IsUnfilled);

    private void OnEdited()
    {
        if (_isLoading)
        {
            return;
        }

        IsDirty = true;
        Refresh();
        _edited(this);
    }

    private void Refresh()
    {
        foreach (var row in Rows)
        {
            row.State = PlacementLocationRuleEvaluator.Evaluate(row.LocationId, Date, Hours, _rules, row.IsClosed);
            row.IsUnfilled = !Hours.IsClosed && !row.State.IsClosed && !row.IsHiddenLocation && (string.IsNullOrWhiteSpace(row.Open) || string.IsNullOrWhiteSpace(row.Close));
        }

        RefreshDuplicates();
    }

    /// <summary>Same name on one shift in two locations (spec §24A.3). "A/B" counts as two people; Closed rows don't count.</summary>
    private void RefreshDuplicates()
    {
        var open = Count(Rows.Where(r => !r.IsClosed).Select(r => r.Open));
        var close = Count(Rows.Where(r => !r.IsClosed).Select(r => r.Close));
        foreach (var row in Rows)
        {
            row.OpenIsDuplicate = !row.IsClosed && Names(row.Open).Any(n => open[n] > 1);
            row.CloseIsDuplicate = !row.IsClosed && Names(row.Close).Any(n => close[n] > 1);
        }

        var duplicates = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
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
}
