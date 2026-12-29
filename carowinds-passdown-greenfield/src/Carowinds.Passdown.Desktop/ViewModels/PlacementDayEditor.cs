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

    /// <summary>Phase 43D2A: the last attempt to save this date failed, so its entries are kept for the next start.</summary>
    internal bool HasFailedSave { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDuplicateWarning))]
    public partial string? DuplicateWarning { get; private set; }

    public bool HasDuplicateWarning => !string.IsNullOrEmpty(DuplicateWarning);

    // ----- Phase 43D1: what was read, what changed since, and saved values that moved on meanwhile -----

    /// <summary>The date as this screen last read or saved it, field by field: what an edit says it replaces.</summary>
    private PlacementDay _saved = PlacementDay.Empty;

    /// <summary>Copy from previous date is waiting to be saved: the whole date is one change.</summary>
    private bool _isReplacement;

    /// <summary>Phase 43D2A: the copy came back from the last run. It covers the fields it had then, not names added since.</summary>
    private bool _isRestored;

    /// <summary>Fields whose saved value changed after this screen read them. Neither value is lost: the saved one stays in the file, the entry on screen.</summary>
    internal IReadOnlyList<PlacementFieldConflict> Conflicts { get; private set; } = [];

    /// <summary>Only what differs from the date as read. Names at a location this screen doesn't show are left alone (a copy replaces them).</summary>
    internal PlacementDayEdit PendingEdit() => Difference(CurrentDay());

    /// <summary>
    /// Phase 43D2A: everything typed here that isn't saved, to keep for the next start: as <see cref="PendingEdit"/>, plus an
    /// entry that isn't allowed (which is never saved, but is still what the user typed).
    /// </summary>
    internal PlacementDayEdit UnsavedEdit() => Difference(new PlacementDay(
        Rows.Select(r => new PlacementAssignment(r.LocationId, (r.Open ?? string.Empty).Trim(), (r.Close ?? string.Empty).Trim(), r.IsClosed)).ToArray(),
        Breakers.Select(b => b.Name ?? string.Empty).ToArray()));

    /// <summary>
    /// Phase 43D2A: puts entries kept from the last run back on screen, on top of the date as loaded, with the values they
    /// replaced then as their starting point. The next save therefore decides exactly as it would have: already saved, still
    /// free to save, or changed since (a conflict for the user).
    /// </summary>
    internal void Restore(PlacementDayEdit edit)
    {
        _saved = _saved.With(edit.Fields.Select(f => (f.Field, f.Expected)));
        _isReplacement = edit.IsAllOrNothing;
        _isRestored = true;
        Fill([.. edit.Fields.Select(f => (f.Field, f.Value))]);
        foreach (var row in Rows)
        {
            row.SavedOpen = _saved.Value(PlacementField.Open(row.LocationId));
            row.SavedClose = _saved.Value(PlacementField.Close(row.LocationId));
            row.RefreshNames();
        }

        IsDirty = true;
        Refresh();
    }

    private PlacementDayEdit Difference(PlacementDay target)
    {
        if (!_isReplacement || _isRestored)
        {
            var shown = Rows.Select(r => r.LocationId).ToHashSet(StringComparer.Ordinal);
            target = new PlacementDay([.. target.Assignments, .. _saved.Assignments.Where(a => !shown.Contains(a.LocationId))], target.Breakers);
        }

        return PlacementDayEdit.Between(Date, _saved, target, _isReplacement);
    }

    /// <summary>
    /// Takes in what a save did. Saved fields become this screen's starting point. A field nobody touched here follows the
    /// file. One typed in while the save ran keeps its older starting point, so the next save still notices a conflict.
    /// Returns true when the screen's text changed.
    /// </summary>
    internal bool Accept(PlacementDayEdit edit, PlacementEditResult result)
    {
        Conflicts = result.Conflicts;
        if (Conflicts.Count > 0)
        {
            IsDirty = true;
            if (edit.IsAllOrNothing)
            {
                return false;
            }
        }

        if (edit.IsAllOrNothing)
        {
            if (result.Refused.Count > 0)
            {
                IsDirty = true; // Phase 43D4A: nothing of the copy was saved; it is tried again without what isn't allowed
                return false;
            }

            _isReplacement = false;
        }

        var typed = UnsavedFields();
        var sent = edit.Fields.Select(f => f.Field).ToHashSet();
        var held = Conflicts.Select(c => c.Field).ToHashSet();
        var readNow = new List<(PlacementField, string)>();
        var refill = new List<(PlacementField, string)>();
        foreach (var field in PlacementDay.FieldsOf(_saved, result.Day))
        {
            var value = result.Day.Value(field);
            if (held.Contains(field) || value == _saved.Value(field))
            {
                continue;
            }

            if (sent.Contains(field) || !IsShown(field))
            {
                readNow.Add((field, value));
            }
            else if (!typed.Contains(field))
            {
                readNow.Add((field, value));
                refill.Add((field, value));
            }
        }

        TakeIn(readNow, refill);
        return refill.Count > 0;
    }

    private void TakeIn(List<(PlacementField, string)> read, List<(PlacementField, string)> refill)
    {
        _saved = _saved.With(read);
        Fill(refill);
        foreach (var row in Rows)
        {
            row.SavedOpen = _saved.Value(PlacementField.Open(row.LocationId));
            row.SavedClose = _saved.Value(PlacementField.Close(row.LocationId));
            row.RefreshNames();
        }
    }

    // ----- Phase 43D4: the file was changed by synchronization while this date is on screen -----

    /// <summary>The fields whose text here isn't what was read: typed, not allowed, refused by a failed save, or in conflict.</summary>
    internal HashSet<PlacementField> UnsavedFields() => [.. UnsavedEdit().Fields.Select(f => f.Field)];

    internal bool HasUnsavedEntries => (IsDirty || HasFailedSave || Conflicts.Count > 0 || HasBlockedEntries) && UnsavedFields().Count > 0;

    /// <summary>Whether the rows are exactly these locations, so nothing has to be laid out again.</summary>
    internal bool Shows(IReadOnlyList<PlacementLocation> shown, IReadOnlyDictionary<string, string> colors) => CanKeepRows(shown, colors);

    /// <summary>
    /// The date as it is saved now. A field nobody is working on follows it. One with an entry that isn't saved, and the one with the
    /// keyboard focus, keep their text and their older starting point: the next save then finds the newer value and asks, as always.
    /// </summary>
    /// <returns>Whether a field with the focus still waits, and whether the text on screen changed.</returns>
    internal (bool IsWaiting, bool IsChanged) Follow(PlacementDay day, PlacementField? focused)
    {
        if (_isReplacement)
        {
            return (false, false); // a copied date is one change to the date as it was read
        }

        var typed = UnsavedFields();
        var read = new List<(PlacementField, string)>();
        var refill = new List<(PlacementField, string)>();
        var isWaiting = false;
        foreach (var field in PlacementDay.FieldsOf(_saved, day))
        {
            var value = day.Value(field);
            if (value == _saved.Value(field) || typed.Contains(field))
            {
                continue;
            }

            if (field == focused)
            {
                isWaiting = true;
                continue;
            }

            read.Add((field, value));
            if (IsShown(field))
            {
                refill.Add((field, value));
            }
        }

        if (read.Count > 0)
        {
            TakeIn(read, refill);
            IsClosedAndEmpty = Hours.IsClosed && !_saved.Assignments.Any(a => a.HasNames) && _saved.Breakers.All(string.IsNullOrWhiteSpace) && typed.Count == 0;
        }

        return (isWaiting, refill.Count > 0);
    }

    /// <summary>The user keeps what is on screen: the saved values they were shown are now what the next save replaces.</summary>
    internal void KeepEntries()
    {
        _saved = _saved.With(Conflicts.Select(c => (c.Field, c.Saved)));
        Conflicts = [];
        IsDirty = true;
    }

    /// <summary>The user takes the saved values for the conflicting fields; other unsaved entries stay. False for a copy, which is dropped as a whole by re-reading the date.</summary>
    internal bool UseSavedValues()
    {
        var conflicts = Conflicts;
        Conflicts = [];
        if (_isReplacement)
        {
            IsDirty = false;
            return false;
        }

        _saved = _saved.With(conflicts.Select(c => (c.Field, c.Saved)));
        foreach (var row in Rows)
        {
            row.SavedOpen = _saved.Value(PlacementField.Open(row.LocationId));
            row.SavedClose = _saved.Value(PlacementField.Close(row.LocationId));
        }

        Fill([.. conflicts.Select(c => (c.Field, c.Saved))]);
        IsDirty = true; // anything else still unsaved goes with the next save
        return true;
    }

    private bool IsShown(PlacementField field) => field.Kind == PlacementFieldKind.Breaker || Rows.Any(r => r.LocationId == field.LocationId);

    /// <summary>Puts saved values in their fields without reporting an edit.</summary>
    private void Fill(IReadOnlyList<(PlacementField Field, string Value)> values)
    {
        if (values.Count == 0)
        {
            return;
        }

        _isLoading = true;
        try
        {
            foreach (var (field, value) in values)
            {
                if (field.Kind == PlacementFieldKind.Breaker)
                {
                    Breakers[field.Slot].Name = value;
                }
                else if (Rows.FirstOrDefault(r => r.LocationId == field.LocationId) is { } row)
                {
                    switch (field.Kind)
                    {
                        case PlacementFieldKind.Open: row.SavedOpen = row.Open = value; break;
                        case PlacementFieldKind.Close: row.SavedClose = row.Close = value; break;
                        default: row.IsClosed = value.Length > 0; break;
                    }
                }
            }
        }
        finally
        {
            _isLoading = false;
        }

        Refresh();
    }

    /// <summary>Copy from previous date: shows <paramref name="day"/> as one unsaved change to the date as it was read.</summary>
    internal void Replace(IReadOnlyList<PlacementLocation> shown, IReadOnlyDictionary<string, string> colors, PlacementDay day, PlacementRuleSet rules)
    {
        var saved = _saved;
        Load(shown, colors, day, rules);
        _saved = saved;
        foreach (var row in Rows)
        {
            // Phase 43D4A: what the copy replaces, not the copy itself, or a name refused meanwhile would count as saved.
            row.SavedOpen = _saved.Value(PlacementField.Open(row.LocationId));
            row.SavedClose = _saved.Value(PlacementField.Close(row.LocationId));
            row.RefreshNames();
        }

        _isReplacement = true;
        IsDirty = true;
    }

    /// <summary>Lays out one row per location in <paramref name="shown"/> and fills them from <paramref name="day"/>.</summary>
    internal void Load(IReadOnlyList<PlacementLocation> shown, IReadOnlyDictionary<string, string> colors, PlacementDay day, PlacementRuleSet? rules = null)
    {
        _rules = rules ?? _rules;
        _saved = day;
        _isReplacement = false;
        _isRestored = false;
        HasFailedSave = false;
        Conflicts = [];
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
    /// The placement as shown (trimmed), for the picture, the panel and the comparison with what was read; it is never saved
    /// as a whole (<see cref="PendingEdit"/>). Phase 40D (R3): a new Admissions One entry that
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
