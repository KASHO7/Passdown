using System.Globalization;
using Avalonia.Media;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Documents.Placement;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

public enum PlacementInsightsPage
{
    People,
    Locations,
    Names,
}

/// <summary>
/// Phase 44B2, redrawn in RC.19 Stage 7 (spec §24A.15; design approved 2026-12-31): Placement's Insights. People and Locations,
/// each a list with the dates of all four periods and the selected one's details, and the list of names that aren't on the
/// roster, all from one <see cref="PlacementInsights"/>. Read-only. Nothing here saves, corrects a name or suggests who
/// should be placed. A date opens in Day view. Only the view on screen is built.
/// </summary>
public sealed partial class PlacementInsightsViewModel : ObservableObject
{
    internal const int LatestDates = 4;

    private static readonly CultureInfo UnitedStates = CultureInfo.GetCultureInfo("en-US");

    private readonly Func<DateOnly, Task> _openDay;
    private readonly Func<DateOnly> _today;
    private PlacementInsights? _data;
    private IReadOnlyDictionary<string, IBrush> _brushes = new Dictionary<string, IBrush>();
    private bool _isRosterReadable = true;
    private bool _building;
    private string? _personId;
    private string? _personPlaceId;
    private string? _placeId;
    private string? _placePersonId;
    private string? _nameKey;

    public PlacementInsightsViewModel(Func<DateOnly, Task> openDay, Func<DateOnly> today)
    {
        _openDay = openDay ?? throw new ArgumentNullException(nameof(openDay));
        _today = today ?? throw new ArgumentNullException(nameof(today));
        SelectedPeriod = PeriodOptions[1];
    }

    // ----- What is shown -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPeople), nameof(IsLocations), nameof(IsNames), nameof(IsViewShown), nameof(SearchLabel))]
    public partial PlacementInsightsPage View { get; private set; }

    public bool IsPeople => View == PlacementInsightsPage.People;

    public bool IsLocations => View == PlacementInsightsPage.Locations;

    /// <summary>The page behind Actions → Names to check.</summary>
    public bool IsNames => View == PlacementInsightsPage.Names;

    public bool IsViewShown => !IsNames;

    public string SearchLabel => IsLocations ? "Find a location" : "Find a person";

    private PlacementInsightsPage _before;

    [RelayCommand]
    private void Show(PlacementInsightsPage view)
    {
        if (view == View)
        {
            return;
        }

        if (!IsNames)
        {
            _before = View;
        }

        ShowsAllDates = false;
        SearchText = string.Empty;
        View = view;
        Build();
    }

    /// <summary>Back from the names to the view it was opened from.</summary>
    [RelayCommand]
    private void Back() => Show(_before);

    public static IReadOnlyList<PlacementInsightsPeriodOption> PeriodOptions { get; } =
    [
        new("Last 30 days", PlacementInsightsPeriodKind.Last30Days),
        new("Last 90 days", PlacementInsightsPeriodKind.Last90Days),
        new("This year", PlacementInsightsPeriodKind.ThisYear),
        new("All saved dates", PlacementInsightsPeriodKind.AllSaved),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLast30Days), nameof(IsLast90Days), nameof(IsThisYear), nameof(IsAllSaved), nameof(MostTitle))]
    public partial PlacementInsightsPeriodOption SelectedPeriod { get; set; }

    public bool IsLast30Days => SelectedPeriod.Kind == PlacementInsightsPeriodKind.Last30Days;

    public bool IsLast90Days => SelectedPeriod.Kind == PlacementInsightsPeriodKind.Last90Days;

    public bool IsThisYear => SelectedPeriod.Kind == PlacementInsightsPeriodKind.ThisYear;

    public bool IsAllSaved => SelectedPeriod.Kind == PlacementInsightsPeriodKind.AllSaved;

    [RelayCommand]
    private void ShowPeriod(PlacementInsightsPeriodKind kind) => SelectedPeriod = PeriodOptions.Single(o => o.Kind == kind);

    /// <summary>"Most often, this year": the heading of what follows the chosen period.</summary>
    public string MostTitle => $"Most often, {PeriodWords}";

    private string PeriodWords => SelectedPeriod.Kind switch
    {
        PlacementInsightsPeriodKind.Last30Days => "last 30 days",
        PlacementInsightsPeriodKind.Last90Days => "last 90 days",
        PlacementInsightsPeriodKind.ThisYear => "this year",
        _ => "all saved dates",
    };

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    partial void OnSelectedPeriodChanged(PlacementInsightsPeriodOption value) => Build();

    partial void OnSearchTextChanged(string value) => Build();

    /// <summary>"Sep 23 – Dec 21 · 56 dates with a placement".</summary>
    [ObservableProperty]
    public partial string? PeriodText { get; private set; }

    /// <summary>Why there is nothing to show, instead of zeros.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmptyText), nameof(HasContent))]
    public partial string? EmptyText { get; private set; }

    public bool HasEmptyText => EmptyText is not null;

    public bool HasContent => EmptyText is null;

    /// <summary>"18 assignments in this period with names not on the roster": what the counts of people leave out, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnresolvedText))]
    public partial string? UnresolvedText { get; private set; }

    public bool HasUnresolvedText => UnresolvedText is not null;

    /// <summary>The Actions menu's entry: "Names to check (5)".</summary>
    [ObservableProperty]
    public partial string NamesMenuText { get; private set; } = "Names to check";

    // ----- Data -----

    /// <summary>Takes the saved placements and what goes with them; everything on screen follows, selections stay.</summary>
    public void Load(
        IReadOnlyDictionary<DateOnly, PlacementDay> saved, IReadOnlyList<PlacementLocation> locations, PlacementRuleSet rules, AdmissionsRoster roster, bool isRosterReadable)
    {
        _data = PlacementInsights.Create(saved, roster, locations, rules, _today());
        _isRosterReadable = isRosterReadable;
        _brushes = PlacementTableBuilder.ColorsFor(locations, rules).ToDictionary(c => c.Key, c => (IBrush)SolidColorBrush.Parse(c.Value), StringComparer.Ordinal);
        NamesMenuText = _data.Unresolved.Count == 0 ? "Names to check" : $"Names to check ({_data.Unresolved.Count})";
        Build();
    }

    /// <summary>Another Placement view is shown: nothing is kept in memory but what was selected.</summary>
    internal void Clear()
    {
        _data = null;
        (People, PersonDetail, Locations, LocationDetail, Names, NameDetail) = ([], null, [], null, [], null);
        (SelectedPerson, SelectedLocation, SelectedName) = (null, null, null);
    }

    private PlacementInsightsPeriod Period => _data!.Period(SelectedPeriod.Kind);

    private void Build()
    {
        if (_data is not { } data || _building)
        {
            return;
        }

        Rebuild(() => BuildView(data));
    }

    private void BuildView(PlacementInsights data)
    {
        var period = IsNames ? data.Period(PlacementInsightsPeriodKind.AllSaved) : Period; // the names are of all saved dates
        var dates = data.Count(null, null, period).Dates;
        PeriodText = period.IsEmpty ? "No dates yet this year" : $"{Span(period)} · {Plural(dates, "date")} with a placement";
        EmptyText = !_isRosterReadable
            ? "The Admissions Roster on this computer couldn't be read, so Insights can't tell who is who. Saved placements are not affected."
            : data.FirstDate is null
                ? "No saved placements before today yet. Insights counts them once their date has passed."
                : data.People.Count == 0 && !IsNames
                    ? "Nobody is on the Admissions Roster yet, so there is nobody to count for. Add people in Settings → Admissions Roster."
                    : null;
        var open = data.CountUnresolved(null, period).Assignments;
        UnresolvedText = open == 0 ? null : $"{Plural(open, "assignment")} in this period with names not on the roster";
        if (HasEmptyText)
        {
            return;
        }

        switch (View)
        {
            case PlacementInsightsPage.People:
                BuildPeople(data);
                break;
            case PlacementInsightsPage.Locations:
                BuildLocations(data);
                break;
            default:
                BuildNames(data);
                break;
        }
    }

    /// <summary>What the lists report while they are refilled isn't somebody's choice.</summary>
    private void Rebuild(Action build)
    {
        _building = true;
        try
        {
            build();
        }
        finally
        {
            _building = false;
        }
    }

    // ----- People -----

    /// <summary>Group headings and people, by name inside each group; never by count.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PlacementInsightsSummary> People { get; private set; } = [];

    [ObservableProperty]
    public partial PlacementInsightsSummary? SelectedPerson { get; set; }

    [ObservableProperty]
    public partial PlacementInsightsDetail? PersonDetail { get; private set; }

    partial void OnSelectedPersonChanged(PlacementInsightsSummary? value)
    {
        if (!_building && value is { Id: { } id } && id != _personId && _data is { } data)
        {
            (_personId, _personPlaceId, ShowsAllDates) = (id, null, false);
            Rebuild(() => BuildPerson(data));
        }
    }

    private void BuildPeople(PlacementInsights data)
    {
        var list = new List<PlacementInsightsSummary>();
        foreach (var (title, members) in Groups(data))
        {
            var shown = members.Where(m => Matches(m.DisplayName, SearchText)).ToArray();
            if (shown.Length > 0)
            {
                list.Add(PlacementInsightsSummary.Heading(title));
                list.AddRange(shown.Select(m => PersonSummary(data, m, title)));
            }
        }

        People = list;
        var selected = list.FirstOrDefault(p => p.Id is not null && p.Id == _personId) ?? list.FirstOrDefault(p => p.Id is not null);
        _personId = selected?.Id;
        SelectedPerson = selected;
        BuildPerson(data);
    }

    private PlacementInsightsSummary PersonSummary(PlacementInsights data, AdmissionsRosterMember member, string group)
    {
        var period = Period;
        var places = data.Places.Select(p => (Place: p, data.Count(member.Id, p.Id, period).Dates)).ToArray();
        var used = places.Count(p => p.Dates > 0);
        var possible = places.Count(p => p.Dates > 0 || (!p.Place.IsHidden && PlacementInsights.IsEligible(member, p.Place)));
        var most = places.Select(p => (Name: PlaceName(p.Place), p.Dates)).Append((Name: BreakerAndFloat, data.Count(member.Id, PlacementInsightsPlace.BreakerFloatId, period).Dates))
            .MaxBy(p => p.Dates); // the first of equals, in the list's order
        return Summary(data, member.Id, member.DisplayName, group, null, k => data.Count(member.Id, null, k), most, null, $"{used} of {possible}", $"at {used} of {possible} locations");
    }

    private void BuildPerson(PlacementInsights data)
    {
        if (data.People.FirstOrDefault(p => p.Id == _personId) is not { } member)
        {
            PersonDetail = null;
            return;
        }

        var period = Period;
        var rows = new List<PlacementInsightsRow>();
        var placed = 0;
        foreach (var place in data.Places)
        {
            var count = data.Count(member.Id, place.Id, period);
            if (place.IsHidden && count.LastEver is null)
            {
                continue;
            }

            placed += count.Dates > 0 ? 1 : 0;
            // Somebody with earlier dates there keeps the numbers; the reason is for a line that could only be zeros.
            var reason = count.LastEver is not null ? null
                : !PlacementInsights.IsEligible(member, place) ? "Supervisor & Above only"
                : data.IsClosedThroughout(place, period) ? "Closed for the whole period" : null;
            rows.Add(Row(data, place.Id, PlaceName(place), BrushOf(place.Id), k => data.Count(member.Id, place.Id, k), reason));
        }

        rows.Add(Row(data, PlacementInsightsPlace.BreakerFloatId, BreakerAndFloat, null, k => data.Count(member.Id, PlacementInsightsPlace.BreakerFloatId, k), null, isBreaker: true));
        var total = data.Count(member.Id, null, period);
        PersonDetail = Detail(
            data, member.DisplayName,
            member.IsActive ? $"{GroupName(member)} today" : $"Inactive today ({GroupName(member)})",
            total.Dates == 0
                ? "No saved placement in this period"
                : $"{Plural(total.Dates, "date")} placed{(placed == 0 ? string.Empty : $", at {Plural(placed, "location")}")} · {Plural(total.Assignments, "assignment")} on those dates",
            rows, member.Id, null);
        SelectRow(PersonDetail, _personPlaceId);
    }

    // ----- Locations -----

    [ObservableProperty]
    public partial IReadOnlyList<PlacementInsightsSummary> Locations { get; private set; } = [];

    [ObservableProperty]
    public partial PlacementInsightsSummary? SelectedLocation { get; set; }

    [ObservableProperty]
    public partial PlacementInsightsDetail? LocationDetail { get; private set; }

    partial void OnSelectedLocationChanged(PlacementInsightsSummary? value)
    {
        if (!_building && value is { Id: { } id } && id != _placeId && _data is { } data)
        {
            (_placeId, _placePersonId, ShowsAllDates) = (id, null, false);
            Rebuild(() => BuildLocation(data));
        }
    }

    private void BuildLocations(PlacementInsights data)
    {
        var list = data.Places.Where(p => Matches(p.Name, SearchText)).Select(p => LocationSummary(data, p, PlaceName(p))).ToList();
        if (Matches(BreakerAndFloat, SearchText))
        {
            list.Add(LocationSummary(data, PlacementInsights.BreakerFloat, BreakerAndFloat));
        }

        Locations = list;
        var selected = list.FirstOrDefault(p => p.Id == _placeId) ?? list.FirstOrDefault();
        _placeId = selected?.Id;
        SelectedLocation = selected;
        BuildLocation(data);
    }

    private PlacementInsightsSummary LocationSummary(PlacementInsights data, PlacementInsightsPlace place, string name)
    {
        var period = Period;
        var people = data.People.Select(m => (Member: m, data.Count(m.Id, place.Id, period).Dates)).ToArray();
        var active = people.Where(p => p.Member.IsActive).ToArray();
        var used = active.Count(p => p.Dates > 0);
        var possible = active.Count(p => p.Dates > 0 || PlacementInsights.IsEligible(p.Member, place));
        var most = people.Select(p => (Name: p.Member.DisplayName, p.Dates)).DefaultIfEmpty().MaxBy(p => p.Dates);
        var isClosed = data.IsClosedThroughout(place, period);
        return Summary(data, place.Id, name, null, BrushOf(place.Id), k => data.Count(null, place.Id, k), most, isClosed ? "Closed for the whole period" : null,
            isClosed ? string.Empty : $"{used} of {possible}", $"{used} of {possible} active people");
    }

    private void BuildLocation(PlacementInsights data)
    {
        var place = _placeId == PlacementInsightsPlace.BreakerFloatId ? PlacementInsights.BreakerFloat : data.Places.FirstOrDefault(p => p.Id == _placeId);
        if (place is null)
        {
            LocationDetail = null;
            return;
        }

        var period = Period;
        var counts = data.People.Select(m => (Member: m, Count: data.Count(m.Id, place.Id, period))).ToArray();
        // Active people first, whoever was there longest ago at the top (never: first). Others only with history there.
        var rows = counts.Where(c => c.Count.LastEver is not null || (c.Member.IsActive && PlacementInsights.IsEligible(c.Member, place)))
            .OrderBy(c => !c.Member.IsActive).ThenBy(c => c.Count.LastEver ?? DateOnly.MinValue)
            .Select(c => Row(data, c.Member.Id, c.Member.DisplayName, null, k => data.Count(c.Member.Id, place.Id, k), null, isInactive: !c.Member.IsActive, isBreaker: place.IsBreakerFloat))
            .ToList();
        if (data.CountUnresolved(place.Id, period).LastEver is not null)
        {
            rows.Add(Row(data, PlacementInsightsRow.UnresolvedId, "Names to check", null, k => data.CountUnresolved(place.Id, k), null, isBreaker: place.IsBreakerFloat));
        }

        var total = data.Count(null, place.Id, period);
        LocationDetail = Detail(
            data, place.IsBreakerFloat ? "Breaker and Float (not separated)" : PlaceName(place),
            place.IsBreakerFloat ? "Saved placements don't say which of the two" : PlacementEligibility.IsRestricted(place.Id) ? "Supervisor & Above only" : "Any active person",
            data.IsClosedThroughout(place, period) ? "Closed for the whole period"
                : total.Dates == 0 ? "No saved placement in this period"
                : $"{Plural(counts.Count(c => c.Count.Dates > 0), "person", "people")} placed here on {Plural(total.Dates, "date")} · {Plural(total.Assignments, "assignment")}",
            rows, null, place.Id);
        SelectRow(LocationDetail, _placePersonId);
    }

    // ----- The selected line's dates (People and Locations) -----

    /// <summary>The line whose dates are listed below the table; one for each table, since a list drops a selection it doesn't hold.</summary>
    [ObservableProperty]
    public partial PlacementInsightsRow? SelectedPersonRow { get; set; }

    [ObservableProperty]
    public partial PlacementInsightsRow? SelectedLocationRow { get; set; }

    private PlacementInsightsRow? SelectedRow => IsPeople ? SelectedPersonRow : IsLocations ? SelectedLocationRow : null;

    [ObservableProperty]
    public partial string? DatesTitle { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<PlacementInsightsDateLink> Dates { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoreDates))]
    public partial string? AllDatesText { get; private set; }

    public bool HasMoreDates => AllDatesText is not null;

    [ObservableProperty]
    public partial bool ShowsAllDates { get; private set; }

    partial void OnSelectedPersonRowChanged(PlacementInsightsRow? value)
    {
        if (!_building && IsPeople && value is not null)
        {
            (_personPlaceId, ShowsAllDates) = (value.Id, false);
            BuildDates();
        }
    }

    partial void OnSelectedLocationRowChanged(PlacementInsightsRow? value)
    {
        if (!_building && IsLocations && value is not null)
        {
            (_placePersonId, ShowsAllDates) = (value.Id, false);
            BuildDates();
        }
    }

    [RelayCommand]
    private void ToggleAllDates()
    {
        ShowsAllDates = !ShowsAllDates;
        BuildDates();
    }

    /// <summary>The line chosen before, or the one with the most dates in the period.</summary>
    private void SelectRow(PlacementInsightsDetail detail, string? id)
    {
        var row = detail.Rows.FirstOrDefault(r => r.Id == id) ?? detail.Rows.Where(r => !r.IsUnresolved && !r.HasReason).MaxBy(r => r.Dates) ?? detail.Rows.FirstOrDefault();
        if (IsPeople)
        {
            SelectedPersonRow = row;
        }
        else
        {
            SelectedLocationRow = row;
        }

        BuildDates();
    }

    private void BuildDates()
    {
        if (_data is not { } data || SelectedRow is not { } row || (IsPeople ? _personId : _placeId) is not { } owner)
        {
            (DatesTitle, Dates, AllDatesText) = (null, [], null);
            return;
        }

        var (subject, place) = IsPeople ? (owner, row.Id) : (row.Id, owner);
        var entries = (row.IsUnresolved
            ? data.Unresolved.SelectMany(u => data.Entries(u.Key, place, Period)).GroupBy(e => e.Date)
                .Select(g => new PlacementInsightsEntry(g.Key, g.Sum(e => e.Opening), g.Sum(e => e.Closing))).OrderBy(e => e.Date).ToArray()
            : data.Entries(subject, place, Period)).Reverse().ToArray();
        DatesTitle = entries.Length == 0
            ? $"{row.FullName}, {PeriodWords}: no dates"
            : $"{row.FullName}, {PeriodWords}: {row.SplitText}";
        Dates = entries.Take(ShowsAllDates ? int.MaxValue : LatestDates).Select(e => new PlacementInsightsDateLink(e.Date, WeekDate(e.Date, data.Today), Shift(e, place == PlacementInsightsPlace.BreakerFloatId))).ToArray();
        AllDatesText = entries.Length <= LatestDates ? null : ShowsAllDates ? "Show fewer" : $"All {entries.Length} dates";
    }

    /// <summary>Opens a date in Day view, like Overview. The Passdown date is not changed.</summary>
    [RelayCommand]
    private Task OpenDateAsync(DateOnly date) => _openDay(date);

    // ----- Names to check (read-only: nothing is matched, corrected or remembered here) -----

    [ObservableProperty]
    public partial IReadOnlyList<PlacementInsightsListItem> Names { get; private set; } = [];

    [ObservableProperty]
    public partial PlacementInsightsListItem? SelectedName { get; set; }

    [ObservableProperty]
    public partial PlacementInsightsNameDetail? NameDetail { get; private set; }

    [ObservableProperty]
    public partial string? NamesText { get; private set; }

    partial void OnSelectedNameChanged(PlacementInsightsListItem? value)
    {
        if (!_building && value is { Id: { } id } && _data is { } data)
        {
            _nameKey = id;
            BuildName(data);
        }
    }

    private void BuildNames(PlacementInsights data)
    {
        var all = data.Period(PlacementInsightsPeriodKind.AllSaved);
        Names = data.Unresolved.Select(u =>
        {
            var dates = Plural(data.Count(u.Key, null, all).Dates, "date");
            return new PlacementInsightsListItem(u.Key, u.Text, dates, $"{u.Text}, {dates}");
        }).ToArray();
        NamesText = Names.Count == 0
            ? "Every name in the saved placements before today is on the roster."
            : "These texts in saved placements aren't the name of anyone on the roster. They count for nobody; Insights never guesses who is meant.";
        SelectedName = Names.FirstOrDefault(n => n.Id == _nameKey) ?? Names.FirstOrDefault();
        BuildName(data);
    }

    private void BuildName(PlacementInsights data)
    {
        if (SelectedName is not { Id: { } key } item)
        {
            NameDetail = null;
            return;
        }

        var all = data.Period(PlacementInsightsPeriodKind.AllSaved);
        var count = data.Count(key, null, all);
        var rows = data.Places.Append(PlacementInsights.BreakerFloat)
            .SelectMany(p => data.Entries(key, p.Id).Select(e => (e.Date, Row: new PlacementInsightsNameRow(e.Date, WeekDate(e.Date, data.Today), PlaceName(p), Shift(e, p.IsBreakerFloat)))))
            .OrderByDescending(r => r.Date).Select(r => r.Row).ToArray();
        NameDetail = new PlacementInsightsNameDetail($"“{item.Name}”", $"{Plural(count.Dates, "date")} · {Plural(count.Assignments, "assignment")} in all saved dates", rows);
    }

    // ----- Shared -----

    private const string BreakerAndFloat = "Breaker and Float";

    private static IEnumerable<(string Title, AdmissionsRosterMember[] Members)> Groups(PlacementInsights data) =>
    [
        ("Supervisor & Above", [.. data.People.Where(m => m is { IsActive: true, IsSupervisor: true })]),
        ("Team Lead", [.. data.People.Where(m => m is { IsActive: true, IsSupervisor: false })]),
        ("Inactive", [.. data.People.Where(m => !m.IsActive)]),
    ];

    private static string GroupName(AdmissionsRosterMember member) => member.IsSupervisor ? "Supervisor & Above" : "Team Lead";

    private static string PlaceName(PlacementInsightsPlace place) => place.IsHidden ? $"{place.Name} (hidden)" : place.Name;

    private IBrush? BrushOf(string placeId) => _brushes.GetValueOrDefault(placeId);

    private static bool Matches(string name, string search) =>
        search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(part => name.Contains(part, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>All four periods side by side, in <see cref="PeriodOptions"/>' order.</summary>
    private PlacementInsightsCell[] Cells(PlacementInsights data, Func<PlacementInsightsPeriod, PlacementInsightsCount> count) =>
        [.. PeriodOptions.Select(o =>
        {
            var dates = count(data.Period(o.Kind)).Dates;
            return new PlacementInsightsCell(o.Kind, dates, dates.ToString("N0", UnitedStates), o == SelectedPeriod);
        })];

    private static string Said(IReadOnlyList<PlacementInsightsCell> cells) =>
        $"{Plural(cells[0].Dates, "date")} in the last 30 days, {cells[1].Text} in the last 90 days, {cells[2].Text} this year, {cells[3].Text} in all saved dates";

    private PlacementInsightsSummary Summary(
        PlacementInsights data, string id, string name, string? group, IBrush? brush, Func<PlacementInsightsPeriod, PlacementInsightsCount> count,
        (string Name, int Dates) most, string? reason, string used, string usedSaid)
    {
        var cells = Cells(data, count);
        var total = count(Period);
        var last = total.LastEver is { } date ? LongDate(date, data.Today) : "Never saved";
        var ago = total.LastEver is { } d ? Ago(d, data.Today) : null;
        var mostCount = most.Dates == 0 ? null : $"{most.Dates.ToString("N0", UnitedStates)} of {total.Dates.ToString("N0", UnitedStates)}";
        var none = reason ?? "None in this period";
        return new PlacementInsightsSummary(id, name, cells)
        {
            Brush = brush,
            MostText = mostCount is null ? none : most.Name,
            MostCountText = mostCount,
            Share = total.Dates == 0 ? 0 : (double)most.Dates / total.Dates,
            UsedText = used,
            LastText = last,
            HasLast = ago is not null,
            AgoText = ago,
            AutomationName = $"{name}{(group is null ? string.Empty : $", {group}")}: {Said(cells)}; "
                + (mostCount is null ? $"{none.ToLowerInvariant()}" : $"{PeriodWords} most often {most.Name}, {mostCount}, {usedSaid}")
                + (ago is null ? "; never saved" : $"; last placed {last}, {ago}"),
        };
    }

    private PlacementInsightsDetail Detail(
        PlacementInsights data, string title, string? subtitle, string summary, IReadOnlyList<PlacementInsightsRow> rows, string? subject, string? place)
    {
        var most = Math.Max(1, rows.Select(r => r.Dates).DefaultIfEmpty(0).Max());
        var year = data.Period(PlacementInsightsPeriodKind.ThisYear);
        var dates = data.Count(subject, place, year).Dates;
        var months = data.DatesByMonth(subject, place);
        var highest = Math.Max(1, months.Max());
        // Saved dates that begin during this year: a month before them is unknown, not zero.
        var first = data.FirstDate is { } f && f > year.From ? f : year.From;
        var shown = months.Select((count, i) =>
        {
            var month = new DateOnly(data.Today.Year, i + 1, 1);
            var isKnown = !year.IsEmpty && month <= year.To && month.AddMonths(1) > first;
            return new PlacementInsightsMonth(
                month.ToString("MMM", UnitedStates), isKnown ? count.ToString(UnitedStates) : string.Empty, isKnown ? Math.Round(PlacementInsightsMonth.Highest * count / highest) : 0, isKnown);
        }).ToArray();
        var span = year.IsEmpty ? "No dates yet this year"
            : first > year.To ? "No saved dates this year"
            : $"{Span(new PlacementInsightsPeriod(first, year.To))}{(first > year.From ? ", from the first saved date" : string.Empty)}";
        return new PlacementInsightsDetail(
            title, subtitle, summary, [.. rows.Select(r => r with { Share = (double)r.Dates / most })],
            dates.ToString("N0", UnitedStates), dates == 1 ? "date" : "dates", span, shown,
            $"This year so far: {Plural(dates, "date")}, {span}. {string.Join(", ", shown.Where(m => m.IsPast).Select(m => $"{m.Label} {m.CountText}"))}");
    }

    private PlacementInsightsRow Row(
        PlacementInsights data, string id, string name, IBrush? brush, Func<PlacementInsightsPeriod, PlacementInsightsCount> count, string? reason, bool isInactive = false, bool isBreaker = false)
    {
        var cells = Cells(data, count);
        var total = count(Period);
        var last = total.LastEver is { } date ? LongDate(date, data.Today) : "Never saved";
        var split = Split(total, isBreaker);
        return new PlacementInsightsRow(id, name, cells, total.LastEver, reason)
        {
            Brush = brush,
            IsInactive = isInactive,
            SplitText = split,
            FullName = id == PlacementInsightsPlace.BreakerFloatId ? "Breaker and Float (not separated)" : name,
            LastText = last,
            HasLast = total.LastEver is not null,
            AutomationName = $"{name}{(isInactive ? ", inactive" : string.Empty)}: "
                + (reason ?? $"{Said(cells)}; {PeriodWords} {split}; {(total.LastEver is { } d ? $"last placed {last}, {Ago(d, data.Today)}" : "never saved")}"),
        };
    }

    private static string Shift(PlacementInsightsEntry entry, bool isBreaker) => (entry.Opening > 0, entry.Closing > 0) switch
    {
        (true, true) => isBreaker ? "AM, PM" : "Opening, Closing",
        (true, false) => isBreaker ? "AM" : "Opening",
        _ => isBreaker ? "PM" : "Closing",
    };

    private static string Split(PlacementInsightsCount count, bool isBreaker) =>
        isBreaker ? $"{count.Opening} AM, {count.Closing} PM" : $"{count.Opening} opening, {count.Closing} closing";

    private static string Plural(int count, string one, string? many = null) => count == 1 ? $"1 {one}" : $"{count.ToString("N0", UnitedStates)} {many ?? one + "s"}";

    private static string Span(PlacementInsightsPeriod period) => period.From.Year == period.To.Year
        ? $"{period.From.ToString("MMM d", UnitedStates)} – {period.To.ToString("MMM d", UnitedStates)}"
        : $"{period.From.ToString("MMM d, yyyy", UnitedStates)} – {period.To.ToString("MMM d, yyyy", UnitedStates)}";

    /// <summary>"Dec 20", with the year when it isn't this year's.</summary>
    private static string LongDate(DateOnly date, DateOnly today) => date.ToString(date.Year == today.Year ? "MMM d" : "MMM d, yyyy", UnitedStates);

    private static string WeekDate(DateOnly date, DateOnly today) => date.ToString(date.Year == today.Year ? "ddd, MMM d" : "ddd, MMM d, yyyy", UnitedStates);

    internal static string Ago(DateOnly date, DateOnly today)
    {
        var days = today.DayNumber - date.DayNumber;
        return days switch
        {
            1 => "yesterday",
            < 14 => $"{days} days ago",
            < 61 => $"{days / 7} weeks ago",
            < 730 => $"{(int)Math.Round(days / 30.44)} months ago",
            _ => $"{days / 365} years ago",
        };
    }
}
