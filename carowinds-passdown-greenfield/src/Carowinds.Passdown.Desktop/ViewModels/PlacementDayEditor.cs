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

    public PlacementDayEditor(DateOnly date, PlacementParkDay hours, DateOnly today, Action<PlacementDayEditor> edited, PlacementRowActions? actions = null)
    {
        _actions = actions;
        Date = date;
        Hours = hours;
        IsToday = date == today;
        _edited = edited;
        foreach (var slot in PlacementDay.BreakerSlotLabels)
        {
            Breakers.Add(new PlacementBreakerViewModel(slot, OnEdited));
        }
    }

    public DateOnly Date { get; }

    public PlacementParkDay Hours { get; }

    public bool IsToday { get; }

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
            Rows.Clear();
            foreach (var location in shown)
            {
                var assignment = day.For(location.Id);
                var row = new PlacementRowViewModel(location.Id, location.Name, colors[location.Id], location.IsHidden, OnEdited, DateText)
                {
                    Suppress = true,
                    Actions = _actions,
                };
                row.Open = assignment?.Open ?? string.Empty;
                row.Close = assignment?.Close ?? string.Empty;
                row.IsClosed = assignment?.IsClosed ?? false;
                row.Suppress = false;
                Rows.Add(row);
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

    /// <summary>The placement as typed (trimmed). Locations not shown keep nothing.</summary>
    internal PlacementDay CurrentDay() => new(
        Rows.Select(r => new PlacementAssignment(r.LocationId, (r.Open ?? string.Empty).Trim(), (r.Close ?? string.Empty).Trim(), r.IsClosed)).ToArray(),
        Breakers.Select(b => b.Name ?? string.Empty).ToArray());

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
