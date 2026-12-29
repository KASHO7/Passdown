using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Documents.Placement;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 40C Milestone F (spec §24A.2, §24A.13): Placement's Overview, replacing Month. Upcoming lists every date of the shown
/// month from today on; History lists the shown month's saved placements before today, newest first. One search box finds
/// saved placements by name, location or date across every saved date. Selecting a date shows what was placed; Open
/// placement opens it in Day view. Read-only: the Overview never saves and never changes the Passdown date.
/// </summary>
public sealed partial class PlacementOverviewViewModel : ObservableObject
{
    private static readonly CultureInfo UnitedStates = CultureInfo.GetCultureInfo("en-US");

    private readonly Func<DateOnly, Task<PlacementParkDay>> _hours;
    private readonly Func<DateOnly, Task> _openDay;
    private readonly Func<DateOnly> _today;
    private IReadOnlyDictionary<DateOnly, PlacementDay> _saved = new Dictionary<DateOnly, PlacementDay>();
    private IReadOnlyList<PlacementLocation> _locations = [];
    private PlacementRuleSet _rules = PlacementRuleSet.Defaults;
    private IReadOnlyDictionary<string, string> _colors = new Dictionary<string, string>();
    private DateOnly _month;
    private int _generation;

    public PlacementOverviewViewModel(Func<DateOnly, Task<PlacementParkDay>> hours, Func<DateOnly, Task> openDay, Func<DateOnly> today)
    {
        _hours = hours;
        _openDay = openDay;
        _today = today;
    }

    public ObservableCollection<PlacementOverviewEntryViewModel> Entries { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpcoming))]
    public partial bool IsHistory { get; private set; }

    public bool IsUpcoming => !IsHistory;

    /// <summary>Name, location or date. Searches every saved date on the chosen side of today.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching))]
    public partial string SearchText { get; set; } = string.Empty;

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial PlacementOverviewEntryViewModel? SelectedEntry { get; set; }

    public bool HasSelection => SelectedEntry is not null;

    [ObservableProperty]
    public partial PlacementOverviewDetailViewModel? Detail { get; private set; }

    /// <summary>"3 dates" / "Searching all saved dates: 2 match" — factual, read aloud when it changes.</summary>
    [ObservableProperty]
    public partial string? ResultText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoEntries))]
    public partial string? EmptyText { get; private set; }

    public bool HasNoEntries => !string.IsNullOrEmpty(EmptyText);

    /// <summary>Completes when the most recent list rebuild has finished (tests, fixtures).</summary>
    internal Task PendingRefresh { get; private set; } = Task.CompletedTask;

    /// <summary>Reads the saved placements once for the shown month and for searching (the file is small: about 200 dates a year).</summary>
    internal Task LoadAsync(DateOnly month, IReadOnlyDictionary<DateOnly, PlacementDay> saved, IReadOnlyList<PlacementLocation> locations, PlacementRuleSet rules)
    {
        _month = new DateOnly(month.Year, month.Month, 1);
        _saved = saved;
        _locations = locations;
        _rules = rules;
        _colors = PlacementTableBuilder.ColorsFor(locations, rules);
        return Refresh();
    }

    /// <summary>Phase 43D4: saved placements, locations or rules changed while the Overview is shown. The month, list, search and selected date stay.</summary>
    internal Task UpdateAsync(IReadOnlyDictionary<DateOnly, PlacementDay> saved, IReadOnlyList<PlacementLocation> locations, PlacementRuleSet rules)
    {
        (_saved, _locations, _rules, _colors) = (saved, locations, rules, PlacementTableBuilder.ColorsFor(locations, rules));
        return Refresh();
    }

    internal void Clear()
    {
        _generation++;
        Entries.Clear();
        SelectedEntry = null;
        Detail = null;
        ResultText = null;
        EmptyText = null;
    }

    [RelayCommand]
    private Task ShowUpcomingAsync()
    {
        IsHistory = false;
        return Refresh();
    }

    [RelayCommand]
    private Task ShowHistoryAsync()
    {
        IsHistory = true;
        return Refresh();
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    /// <summary>Opens the selected date in Day view (spec §24A.13); the Passdown date is not changed.</summary>
    [RelayCommand]
    private Task OpenPlacementAsync(PlacementOverviewEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        return target is null ? Task.CompletedTask : _openDay(target.Date);
    }

    partial void OnSearchTextChanged(string value) => _ = Refresh();

    partial void OnSelectedEntryChanged(PlacementOverviewEntryViewModel? value) =>
        Detail = value is null ? null : BuildDetail(value.Date, value.Hours, _saved.GetValueOrDefault(value.Date));

    private Task Refresh()
    {
        PendingRefresh = RefreshCoreAsync();
        return PendingRefresh;
    }

    private async Task RefreshCoreAsync()
    {
        var generation = ++_generation;
        var today = _today();
        var query = SearchText.Trim();
        IReadOnlyList<DateOnly> dates;
        if (query.Length > 0)
        {
            dates = _saved.Keys
                .Where(d => IsHistory ? d < today : d >= today)
                .OrderBy(d => IsHistory ? -d.DayNumber : d.DayNumber)
                .ToArray();
        }
        else if (IsHistory)
        {
            dates = _saved.Keys.Where(d => d < today && d.Year == _month.Year && d.Month == _month.Month).OrderByDescending(d => d).ToArray();
        }
        else
        {
            var first = _month < today ? today : _month;
            var last = _month.AddMonths(1).AddDays(-1);
            var list = new List<DateOnly>();
            for (var d = first; d <= last; d = d.AddDays(1))
            {
                list.Add(d);
            }

            dates = list;
        }

        var entries = new List<PlacementOverviewEntryViewModel>();
        foreach (var date in dates)
        {
            var day = _saved.GetValueOrDefault(date);
            string? match = null;
            if (query.Length > 0 && (day is null || (match = Match(date, day, query)) is null))
            {
                continue;
            }

            var hours = await _hours(date).ConfigureAwait(true);
            if (generation != _generation)
            {
                return;
            }

            entries.Add(new PlacementOverviewEntryViewModel(date, date == today, hours, StatusText(date, hours, day), match, _today));
        }

        if (generation != _generation)
        {
            return;
        }

        var selected = SelectedEntry?.Date;
        if (Entries.Select(e => e.Date).SequenceEqual(entries.Select(e => e.Date)))
        {
            // The same dates: only the lines that say something else are exchanged, so the list keeps its scroll position.
            for (var i = 0; i < entries.Count; i++)
            {
                if (Entries[i].AutomationName != entries[i].AutomationName)
                {
                    Entries[i] = entries[i];
                }
            }
        }
        else
        {
            Entries.Clear();
            foreach (var entry in entries)
            {
                Entries.Add(entry);
            }
        }

        var now = Entries.FirstOrDefault(e => e.Date == selected) ?? Entries.FirstOrDefault();
        if (ReferenceEquals(now, SelectedEntry) && now is not null)
        {
            Detail = BuildDetail(now.Date, now.Hours, _saved.GetValueOrDefault(now.Date)); // its line is the same; what was placed may not be
        }

        SelectedEntry = now;
        var monthText = _month.ToString("MMMM yyyy", UnitedStates);
        ResultText = query.Length > 0
            ? $"Searching all saved dates {(IsHistory ? "before today" : "from today on")}: {Count(entries.Count)} {(entries.Count == 1 ? "matches" : "match")}"
            : entries.Count == 0 ? null : Count(entries.Count);
        EmptyText = entries.Count > 0
            ? null
            : query.Length > 0
                ? $"No saved placement {(IsHistory ? "before today" : "from today on")} matches “{query}”."
                : IsHistory
                    ? $"No saved placements before today in {monthText}."
                    : $"{monthText} is in the past. Its saved placements are under History.";
    }

    private static string Count(int dates) => dates == 1 ? "1 date" : $"{dates} dates";

    /// <summary>"Not started", "Park closed", or "Placement saved · 4 assigned · 1 closed" (zero parts left out).</summary>
    internal string StatusText(DateOnly date, PlacementParkDay hours, PlacementDay? day)
    {
        if (day is null || day.IsEmpty)
        {
            return hours.IsClosed ? "Park closed" : "Not started";
        }

        var (assigned, closed) = Counts(date, hours, day);
        var parts = new List<string> { "Placement saved" };
        if (assigned > 0)
        {
            parts.Add($"{assigned} assigned");
        }

        if (closed > 0)
        {
            parts.Add($"{closed} closed");
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Same counting as Day view's summary: names on a location not closed that date are assigned; a closed location without names is closed.</summary>
    private (int Assigned, int Closed) Counts(DateOnly date, PlacementParkDay hours, PlacementDay day)
    {
        int assigned = 0, closed = 0;
        foreach (var location in Shown(day))
        {
            var assignment = day.For(location.Id);
            // Phase 40E: "Closed" typed into a field is a status, not a person.
            var hasNames = assignment is { } a && (PlacementEligibility.Names(a.Open).Count > 0 || PlacementEligibility.Names(a.Close).Count > 0);
            var state = PlacementLocationRuleEvaluator.Evaluate(location.Id, date, hours, _rules, assignment?.IsClosed ?? false);
            if (hasNames && assignment?.IsClosed != true)
            {
                assigned++;
            }
            else if (state.IsClosed)
            {
                closed++;
            }
        }

        return (assigned, closed);
    }

    private IEnumerable<PlacementLocation> Shown(PlacementDay day) =>
        _locations.Where(l => !l.IsHidden || day.For(l.Id) is { IsEmpty: false });

    /// <summary>What a search found on a saved date, e.g. "Synthetic Rivera — Admissions One, Open"; null when nothing matches.</summary>
    internal string? Match(DateOnly date, PlacementDay day, string query)
    {
        foreach (var location in Shown(day))
        {
            if (day.For(location.Id) is not { } a)
            {
                continue;
            }

            if (Contains(a.Open, query))
            {
                return $"{a.Open.Trim()} — {location.Name}, Open";
            }

            if (Contains(a.Close, query))
            {
                return $"{a.Close.Trim()} — {location.Name}, Close";
            }
        }

        for (var slot = 0; slot < day.Breakers.Count && slot < PlacementDay.BreakerSlotLabels.Count; slot++)
        {
            if (Contains(day.Breakers[slot], query))
            {
                return $"{day.Breakers[slot].Trim()} — Breaker / Float {PlacementDay.BreakerSlotLabels[slot]}";
            }
        }

        foreach (var location in Shown(day))
        {
            if (day.For(location.Id) is { } a && (a.Open.Trim().Length > 0 || a.Close.Trim().Length > 0) && Contains(location.Name, query))
            {
                return $"{location.Name}: {Names(a)}";
            }
        }

        string[] dateForms =
        [
            date.ToString("dddd, MMMM d, yyyy", UnitedStates),
            date.ToString("MMM d, yyyy", UnitedStates),
            date.ToString("M/d/yyyy", UnitedStates),
            date.ToString("yyyy-MM-dd", UnitedStates),
        ];
        return dateForms.Any(f => Contains(f, query)) ? string.Empty : null;
    }

    private static bool Contains(string text, string query) => text.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static string Names(PlacementAssignment a) =>
        string.Join(" · ", new[] { (Label: "Open", Name: a.Open.Trim()), (Label: "Close", Name: a.Close.Trim()) }.Where(p => p.Name.Length > 0).Select(p => $"{p.Label} {p.Name}"));

    private PlacementOverviewDetailViewModel BuildDetail(DateOnly date, PlacementParkDay hours, PlacementDay? day)
    {
        var rows = new List<PlacementOverviewDetailRow>();
        var closed = new List<string>();
        if (day is not null)
        {
            foreach (var location in Shown(day))
            {
                var assignment = day.For(location.Id);
                var open = assignment?.Open.Trim() ?? string.Empty;
                var close = assignment?.Close.Trim() ?? string.Empty;
                var state = PlacementLocationRuleEvaluator.Evaluate(location.Id, date, hours, _rules, assignment?.IsClosed ?? false);
                if (open.Length > 0 || close.Length > 0)
                {
                    var color = _colors.GetValueOrDefault(location.Id) ?? "#9AA5B1";
                    rows.Add(new PlacementOverviewDetailRow(location.Name, open, close, SolidColorBrush.Parse(color), state.IsClosed ? state.Reason : null));
                }
                else if (state.IsClosed)
                {
                    closed.Add(location.Name);
                }
            }
        }

        var breakers = day is null
            ? []
            : PlacementDay.BreakerSlotLabels.Select((label, i) => (label, name: i < day.Breakers.Count ? day.Breakers[i].Trim() : string.Empty))
                .Where(p => p.name.Length > 0).Select(p => $"{p.label} {p.name}").ToArray();
        return new PlacementOverviewDetailViewModel(
            date.ToString("dddd, MMMM d, yyyy", UnitedStates),
            PlacementViewModel.DayHoursText(hours),
            rows,
            closed.Count == 0 ? null : "Closed: " + string.Join(", ", closed),
            breakers.Length == 0 ? null : "Breaker / Float: " + string.Join(" · ", breakers),
            day is null || day.IsEmpty ? (hours.IsClosed ? "The park is closed and nothing is placed." : "Nothing placed yet.") : null);
    }
}

/// <summary>One date in the Overview list.</summary>
public sealed class PlacementOverviewEntryViewModel(DateOnly date, bool isToday, PlacementParkDay hours, string statusText, string? matchText, Func<DateOnly> today)
{
    private static readonly CultureInfo UnitedStates = CultureInfo.GetCultureInfo("en-US");

    public DateOnly Date { get; } = date;

    /// <summary>"Thu, Dec 10" — the year is added when it isn't the current year.</summary>
    public string DateText { get; } = date.Year == today().Year ? date.ToString("ddd, MMM d", UnitedStates) : date.ToString("ddd, MMM d, yyyy", UnitedStates);

    public bool IsToday { get; } = isToday;

    public PlacementParkDay Hours { get; } = hours;

    public string HoursText { get; } = hours.ShortText;

    public string StatusText { get; } = statusText;

    public bool IsNotStarted { get; } = statusText == "Not started";

    /// <summary>What a search matched on this date (empty for a date match; null when not searching).</summary>
    public string? MatchText { get; } = string.IsNullOrEmpty(matchText) ? null : matchText;

    public bool HasMatchText => MatchText is not null;

    /// <summary>The hours line, left out under a match and on a park-closed date (its status already says so).</summary>
    public bool ShowsHoursLine => MatchText is null && !Hours.IsClosed;

    public string AutomationName =>
        $"{Date.ToString("dddd, MMMM d, yyyy", UnitedStates)}{(IsToday ? ", today" : string.Empty)}, {HoursText}, {StatusText}{(MatchText is null ? string.Empty : ", " + MatchText)}";
}

/// <summary>The selected date's placement, read-only.</summary>
public sealed record PlacementOverviewDetailViewModel(
    string DateText,
    string HoursText,
    IReadOnlyList<PlacementOverviewDetailRow> Rows,
    string? ClosedText,
    string? BreakersText,
    string? EmptyText)
{
    public bool HasRows => Rows.Count > 0;

    public bool HasClosedText => ClosedText is not null;

    public bool HasBreakersText => BreakersText is not null;

    public bool HasEmptyText => EmptyText is not null;
}

/// <summary>A location with names on the selected date. <see cref="ConflictText"/> is set when that location is closed that date.</summary>
public sealed record PlacementOverviewDetailRow(string Location, string Open, string Close, IBrush ColorBrush, string? ConflictText)
{
    public string OpenText => Open.Length == 0 ? "—" : Open;

    public string CloseText => Close.Length == 0 ? "—" : Close;

    public bool IsConflict => ConflictText is not null;
}
