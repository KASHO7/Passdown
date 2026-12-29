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
    Matrix,
    Gaps,
    Names,
}

/// <summary>
/// Phase 44B2 (spec §24A.15; design approved 2026-12-22): Placement's Insights. Four read-only views and the list of names that
/// aren't on the roster, all from one <see cref="PlacementInsights"/>. Nothing here saves, corrects a name or suggests who
/// should be placed. A date opens in Day view. Only the view on screen is built.
/// </summary>
public sealed partial class PlacementInsightsViewModel : ObservableObject
{
    /// <summary>The same marks everywhere outside Gaps, where the number of days can be chosen.</summary>
    public const int RecentDays = 30;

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
    private string? _gapPlaceId;
    private string? _nameKey;
    private string? _matrixPersonId;

    public PlacementInsightsViewModel(Func<DateOnly, Task> openDay, Func<DateOnly> today)
    {
        _openDay = openDay ?? throw new ArgumentNullException(nameof(openDay));
        _today = today ?? throw new ArgumentNullException(nameof(today));
        SelectedPeriod = PeriodOptions[1];
        SelectedGap = GapOptions[1];
    }

    // ----- What is shown -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPeople), nameof(IsLocations), nameof(IsMatrix), nameof(IsGaps), nameof(IsNames), nameof(IsViewShown), nameof(ShowsPeriod), nameof(ShowsListSearch), nameof(SearchLabel))]
    public partial PlacementInsightsPage View { get; private set; }

    public bool IsPeople => View == PlacementInsightsPage.People;

    public bool IsLocations => View == PlacementInsightsPage.Locations;

    public bool IsMatrix => View == PlacementInsightsPage.Matrix;

    public bool IsGaps => View == PlacementInsightsPage.Gaps;

    /// <summary>The page behind Actions → Names to check.</summary>
    public bool IsNames => View == PlacementInsightsPage.Names;

    public bool IsViewShown => !IsNames;

    public bool ShowsPeriod => View is PlacementInsightsPage.People or PlacementInsightsPage.Locations or PlacementInsightsPage.Matrix;

    public bool ShowsListSearch => IsPeople || IsLocations;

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

    public static IReadOnlyList<PlacementInsightsGapOption> GapOptions { get; } = [new(14), new(30), new(60), new(90)];

    [ObservableProperty]
    public partial PlacementInsightsPeriodOption SelectedPeriod { get; set; }

    [ObservableProperty]
    public partial PlacementInsightsGapOption SelectedGap { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    partial void OnSelectedPeriodChanged(PlacementInsightsPeriodOption value) => Build();

    partial void OnSelectedGapChanged(PlacementInsightsGapOption value) => Build();

    partial void OnSearchTextChanged(string value) => Build();

    /// <summary>"Sep 23 – Dec 21 · 56 dates with a placement".</summary>
    [ObservableProperty]
    public partial string? PeriodText { get; private set; }

    /// <summary>"Bars: dates placed each week".</summary>
    [ObservableProperty]
    public partial string? BarsText { get; private set; }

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
        (People, PersonDetail, Locations, LocationDetail, MatrixRows, GapRows, Names, NameDetail) = ([], null, [], null, [], [], [], null);
        (SelectedPerson, SelectedLocation, SelectedMatrixRow, SelectedName) = (null, null, null, null);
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
        var period = Period;
        var dates = data.Count(null, null, period).Dates;
        PeriodText = period.IsEmpty ? "No dates yet this year" : $"{Span(period)} · {Plural(dates, "date")} with a placement";
        EmptyText = !_isRosterReadable
            ? "The Admissions Roster on this computer couldn't be read, so Insights can't tell who is who. Saved placements are not affected."
            : data.FirstDate is null
                ? "No saved placements before today yet. Insights counts them once their date has passed."
                : data.People.Count == 0 && !IsNames
                    ? "Nobody is on the Admissions Roster yet, so there is nobody to count for. Add people in Settings → Admissions Roster."
                    : null;
        var open = IsGaps ? data.CountUnresolved(null, data.Period(PlacementInsightsPeriodKind.AllSaved)).Assignments : data.CountUnresolved(null, period).Assignments;
        UnresolvedText = open == 0 ? null
            : $"{Plural(open, "assignment")} {(IsGaps ? "in all saved dates" : "in this period")} with names not on the roster";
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
            case PlacementInsightsPage.Matrix:
                BuildMatrix(data);
                break;
            case PlacementInsightsPage.Gaps:
                BuildGaps(data);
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
    public partial IReadOnlyList<PlacementInsightsListItem> People { get; private set; } = [];

    [ObservableProperty]
    public partial PlacementInsightsListItem? SelectedPerson { get; set; }

    [ObservableProperty]
    public partial PlacementInsightsDetail? PersonDetail { get; private set; }

    partial void OnSelectedPersonChanged(PlacementInsightsListItem? value)
    {
        if (!_building && value is { Id: { } id } && id != _personId && _data is { } data)
        {
            (_personId, _personPlaceId, ShowsAllDates) = (id, null, false);
            Rebuild(() => BuildPerson(data));
        }
    }

    private void BuildPeople(PlacementInsights data)
    {
        var period = Period;
        var list = new List<PlacementInsightsListItem>();
        foreach (var (title, members) in Groups(data, includeInactive: true))
        {
            var shown = members.Where(m => Matches(m.DisplayName, SearchText)).ToArray();
            if (shown.Length > 0)
            {
                list.Add(PlacementInsightsListItem.Heading(title, "Dates"));
                list.AddRange(shown.Select(m =>
                {
                    var dates = data.Count(m.Id, null, period).Dates;
                    return new PlacementInsightsListItem(m.Id, m.DisplayName, dates.ToString(UnitedStates), $"{m.DisplayName}, {title}, {Plural(dates, "date")} placed");
                }));
            }
        }

        People = list;
        var selected = list.FirstOrDefault(p => p.Id is not null && p.Id == _personId) ?? list.FirstOrDefault(p => p.Id is not null);
        _personId = selected?.Id;
        SelectedPerson = selected;
        BuildPerson(data);
    }

    private void BuildPerson(PlacementInsights data)
    {
        if (data.People.FirstOrDefault(p => p.Id == _personId) is not { } member)
        {
            PersonDetail = null;
            return;
        }

        var period = Period;
        var buckets = PlacementInsightsBuckets.For(period);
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
            var reason = count.Dates > 0 ? null
                : count.LastEver is null && !PlacementInsights.IsEligible(member, place) ? "Supervisor & Above only"
                : data.IsClosedThroughout(place, period) ? "Closed for the whole period" : null;
            rows.Add(Row(data, place.Id, PlaceName(place), BrushOf(place.Id), count, data.Frequency(member.Id, place.Id, buckets), reason));
        }

        var breaker = data.Count(member.Id, PlacementInsightsPlace.BreakerFloatId, period);
        rows.Add(Row(data, PlacementInsightsPlace.BreakerFloatId, NotSeparated, null, breaker, data.Frequency(member.Id, PlacementInsightsPlace.BreakerFloatId, buckets), null, isBreaker: true));
        var total = data.Count(member.Id, null, period);
        PersonDetail = Detail(
            member.DisplayName,
            member.IsActive ? $"{GroupName(member)} today" : $"Inactive today ({GroupName(member)})",
            total.Dates == 0
                ? "No saved placement in this period"
                : $"{Plural(total.Dates, "date")} placed{(placed == 0 ? string.Empty : $", at {Plural(placed, "location")}")} · {Plural(total.Assignments, "assignment")} on those dates",
            rows, buckets, data, period);
        SelectRow(PersonDetail, _personPlaceId);
    }

    // ----- Locations -----

    [ObservableProperty]
    public partial IReadOnlyList<PlacementInsightsListItem> Locations { get; private set; } = [];

    [ObservableProperty]
    public partial PlacementInsightsListItem? SelectedLocation { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpeningTitle), nameof(ClosingTitle))]
    public partial PlacementInsightsDetail? LocationDetail { get; private set; }

    public string OpeningTitle => _placeId == PlacementInsightsPlace.BreakerFloatId ? "AM" : "Opening";

    public string ClosingTitle => _placeId == PlacementInsightsPlace.BreakerFloatId ? "PM" : "Closing";

    /// <summary>Active people the location may take who weren't placed there in the period, by name, with their last saved date.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PlacementInsightsLastPlaced> NotPlaced { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotPlaced))]
    public partial string? NotPlacedTitle { get; private set; }

    public bool HasNotPlaced => NotPlacedTitle is not null;

    partial void OnSelectedLocationChanged(PlacementInsightsListItem? value)
    {
        if (!_building && value is { Id: { } id } && id != _placeId && _data is { } data)
        {
            (_placeId, _placePersonId, ShowsAllDates) = (id, null, false);
            Rebuild(() => BuildLocation(data));
        }
    }

    private void BuildLocations(PlacementInsights data)
    {
        var period = Period;
        var list = new List<PlacementInsightsListItem>();
        var shown = data.Places.Where(p => Matches(p.Name, SearchText)).ToArray();
        if (shown.Length > 0)
        {
            list.Add(PlacementInsightsListItem.Heading("Location", "People"));
            list.AddRange(shown.Select(p => Item(p, PlaceName(p))));
        }

        if (Matches(NotSeparated, SearchText))
        {
            list.Add(PlacementInsightsListItem.Heading("Breaker and Float", string.Empty));
            list.Add(Item(PlacementInsights.BreakerFloat, NotSeparated));
        }

        Locations = list;
        var selected = list.FirstOrDefault(p => p.Id is not null && p.Id == _placeId) ?? list.FirstOrDefault(p => p.Id is not null);
        _placeId = selected?.Id;
        SelectedLocation = selected;
        BuildLocation(data);

        PlacementInsightsListItem Item(PlacementInsightsPlace place, string name)
        {
            var people = data.People.Count(m => data.Count(m.Id, place.Id, period).Dates > 0);
            var isClosed = people == 0 && data.IsClosedThroughout(place, period);
            return new PlacementInsightsListItem(
                place.Id, name, isClosed ? "Closed" : people.ToString(UnitedStates), $"{name}, {(isClosed ? "closed for the whole period" : Plural(people, "person", "people") + " placed")}", BrushOf(place.Id));
        }
    }

    private void BuildLocation(PlacementInsights data)
    {
        var place = _placeId == PlacementInsightsPlace.BreakerFloatId ? PlacementInsights.BreakerFloat : data.Places.FirstOrDefault(p => p.Id == _placeId);
        if (place is null)
        {
            (NotPlaced, NotPlacedTitle, LocationDetail) = ([], null, null);
            return;
        }

        var period = Period;
        var buckets = PlacementInsightsBuckets.For(period);
        var counts = data.People.Select(m => (Member: m, Count: data.Count(m.Id, place.Id, period))).ToArray();
        var rows = counts.Where(c => c.Count.Dates > 0)
            .Select(c => Row(data, c.Member.Id, c.Member.DisplayName, null, c.Count, data.Frequency(c.Member.Id, place.Id, buckets), null, isInactive: !c.Member.IsActive))
            .ToList();
        var people = rows.Count;
        var unresolved = data.CountUnresolved(place.Id, period);
        if (unresolved.Dates > 0)
        {
            rows.Add(Row(data, PlacementInsightsRow.UnresolvedId, "Names to check", null, unresolved, data.FrequencyUnresolved(place.Id, buckets), null));
        }

        var isClosed = data.IsClosedThroughout(place, period);
        var missing = isClosed ? [] : counts.Where(c => c.Count.Dates == 0 && c.Member.IsActive && PlacementInsights.IsEligible(c.Member, place)).ToArray();
        NotPlaced = missing.Select(c => Last(data, c.Member, c.Count.LastEver, RecentDays)).ToArray();
        NotPlacedTitle = missing.Length == 0 ? null : $"Active, not placed here in this period ({missing.Length})";
        var total = data.Count(null, place.Id, period);
        LocationDetail = Detail(
            place.IsBreakerFloat ? "Breaker / Float (not separated)" : PlaceName(place),
            place.IsBreakerFloat ? "Saved placements don't say which of the two" : null,
            isClosed ? "Closed for the whole period"
                : total.Dates == 0 ? "No saved placement in this period"
                : $"{Plural(people, "person", "people")} placed here on {Plural(total.Dates, "date")} · {Plural(total.Assignments, "assignment")}",
            rows, buckets, data, period);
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

    /// <summary>The line chosen before, or the one with the most recent date.</summary>
    private void SelectRow(PlacementInsightsDetail detail, string? id)
    {
        var row = detail.Rows.FirstOrDefault(r => r.Id == id) ?? detail.Rows.Where(r => r.Dates > 0 && !r.IsUnresolved).MaxBy(r => r.LastEver) ?? detail.Rows.FirstOrDefault();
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
            ? $"{row.Name}: no dates in this period"
            : $"{row.Name}: {row.SplitText}";
        Dates = entries.Take(ShowsAllDates ? int.MaxValue : LatestDates).Select(e => new PlacementInsightsDateLink(e.Date, WeekDate(e.Date, data.Today), Shift(e, place == PlacementInsightsPlace.BreakerFloatId))).ToArray();
        AllDatesText = entries.Length <= LatestDates ? null : ShowsAllDates ? "Show fewer" : $"All {entries.Length} dates";
    }

    /// <summary>Opens a date in Day view, like Overview. The Passdown date is not changed.</summary>
    [RelayCommand]
    private Task OpenDateAsync(DateOnly date) => _openDay(date);

    // ----- Matrix -----

    [ObservableProperty]
    public partial IReadOnlyList<PlacementMatrixColumn> MatrixColumns { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<PlacementMatrixRow> MatrixRows { get; private set; } = [];

    [ObservableProperty]
    public partial PlacementMatrixRow? SelectedMatrixRow { get; set; }

    /// <summary>The selected cell's column; the row is <see cref="SelectedMatrixRow"/>.</summary>
    [ObservableProperty]
    public partial int SelectedMatrixColumn { get; set; }

    /// <summary>The least a column needs; wider when a last date has to show its year. The view widens columns to fill the window.</summary>
    [ObservableProperty]
    public partial double MatrixColumnWidth { get; private set; } = PlacementMatrixColumn.Width;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMatrixAll), nameof(IsMatrixSupervisors), nameof(IsMatrixTeamLeads))]
    public partial AdmissionsRosterGroup? MatrixGroup { get; private set; }

    public bool IsMatrixAll => MatrixGroup is null;

    public bool IsMatrixSupervisors => MatrixGroup == AdmissionsRosterGroup.SupervisorAndAbove;

    public bool IsMatrixTeamLeads => MatrixGroup == AdmissionsRosterGroup.TeamLead;

    [ObservableProperty]
    public partial bool ShowsInactive { get; set; } = true;

    [ObservableProperty]
    public partial string MatrixSearch { get; set; } = string.Empty;

    /// <summary>"Waterpark Gate isn't shown: closed for the whole period." or null.</summary>
    [ObservableProperty]
    public partial string? MatrixNote { get; private set; }

    [ObservableProperty]
    public partial string? MatrixCellTitle { get; private set; }

    [ObservableProperty]
    public partial string? MatrixCellText { get; private set; }

    [ObservableProperty]
    public partial bool CanShowMatrixDates { get; private set; }

    [ObservableProperty]
    public partial bool HasNoMatrixRows { get; private set; }

    [RelayCommand]
    private void ShowMatrixGroup(AdmissionsRosterGroup? group)
    {
        MatrixGroup = group;
        Build();
    }

    partial void OnShowsInactiveChanged(bool value) => Build();

    partial void OnMatrixSearchChanged(string value) => Build();

    partial void OnSelectedMatrixRowChanged(PlacementMatrixRow? value)
    {
        if (!_building && value?.Id is { } id)
        {
            _matrixPersonId = id;
        }

        DescribeCell();
    }

    partial void OnSelectedMatrixColumnChanged(int value) => DescribeCell();

    private void BuildMatrix(PlacementInsights data)
    {
        var period = Period;
        var closed = data.Places.Where(p => data.IsClosedThroughout(p, period)).ToArray();
        // A hidden location is a column only when it has something in the period.
        var places = data.Places.Except(closed).Where(p => !p.IsHidden || data.Count(null, p.Id, period).Dates > 0).ToArray();
        var before = MatrixColumns.ElementAtOrDefault(SelectedMatrixColumn)?.Place.Id;
        var columns = places.Select(p => new PlacementMatrixColumn(p, PlaceName(p), PlacementMatrixColumn.Short(PlaceName(p)), BrushOf(p.Id)))
            .Append(new PlacementMatrixColumn(PlacementInsights.BreakerFloat, "Breaker / Float (not separated)", "Breaker / Float", null)).ToArray();
        MatrixNote = closed.Length == 0 ? null
            : $"{string.Join(", ", closed.Select(p => p.Name))} {(closed.Length == 1 ? "isn't" : "aren't")} shown: closed for the whole period.";

        var rows = new List<PlacementMatrixRow>();
        var hasOtherYear = false;
        foreach (var (title, members) in Groups(data, ShowsInactive).Where(g => MatrixGroup is null || g.Group == MatrixGroup))
        {
            var shown = members.Where(m => Matches(m.DisplayName, MatrixSearch)).ToArray();
            if (shown.Length == 0)
            {
                continue;
            }

            rows.Add(PlacementMatrixRow.Heading($"{title} ({shown.Length})"));
            foreach (var member in shown)
            {
                var cells = columns.Select(c => Cell(data, member, c.Place, period)).ToArray();
                hasOtherYear |= cells.Any(c => c.Count.Dates > 0 && c.Count.LastEver is { } last && last.Year != data.Today.Year);
                var said = columns.Zip(cells).Where(p => p.Second.Count.Dates > 0).Select(p => $"{p.First.Name} {Plural(p.Second.Count.Dates, "date")}, last {p.Second.DateText}").ToArray();
                rows.Add(new PlacementMatrixRow(member.Id, member.DisplayName, cells, $"{member.DisplayName}, {title}: {(said.Length == 0 ? "no saved placement in this period" : string.Join("; ", said))}"));
            }
        }

        MatrixColumnWidth = hasOtherYear ? PlacementMatrixColumn.WidthWithYear : PlacementMatrixColumn.Width;
        MatrixColumns = columns;
        MatrixRows = rows;
        HasNoMatrixRows = rows.Count == 0;
        var column = Array.FindIndex(columns, c => c.Place.Id == before);
        SelectedMatrixColumn = Math.Max(0, column);
        SelectedMatrixRow = rows.FirstOrDefault(r => r.Id is not null && r.Id == _matrixPersonId) ?? rows.FirstOrDefault(r => r.Id is not null);
        _matrixPersonId = SelectedMatrixRow?.Id;
        DescribeCell();
    }

    private static PlacementMatrixCell Cell(PlacementInsights data, AdmissionsRosterMember member, PlacementInsightsPlace place, PlacementInsightsPeriod period)
    {
        var count = data.Count(member.Id, place.Id, period);
        return new PlacementMatrixCell(
            count,
            count.Dates == 0 ? null : count.Dates.ToString(UnitedStates),
            count.Dates == 0 ? null : ShortDate(count.LastEver!.Value, data.Today),
            count.Dates > 0 && data.Recency(count.LastEver, RecentDays) == PlacementRecency.Recent,
            count.LastEver is not null || PlacementInsights.IsEligible(member, place));
    }

    private void DescribeCell()
    {
        if (_data is not { } data || SelectedMatrixRow is not { Id: not null } row || MatrixColumns.ElementAtOrDefault(SelectedMatrixColumn) is not { } column
            || row.Cells.ElementAtOrDefault(SelectedMatrixColumn) is not { } cell)
        {
            (MatrixCellTitle, MatrixCellText, CanShowMatrixDates) = (null, null, false);
            return;
        }

        var count = cell.Count;
        MatrixCellTitle = $"{row.Name}, {column.Name}";
        CanShowMatrixDates = count.Dates > 0;
        MatrixCellText = count.Dates > 0
            ? $"{Plural(count.Dates, "date")} · {Plural(count.Assignments, "assignment")} ({Split(count, column.Place.IsBreakerFloat)}) · last {LongDate(count.LastEver!.Value, data.Today)}"
            : count.LastEver is { } last ? $"none in this period · last {LongDate(last, data.Today)}"
            : !cell.IsPossible ? "Supervisor & Above only"
            : "none saved";
    }

    /// <summary>The selected cell's dates, in People.</summary>
    [RelayCommand]
    private void ShowMatrixDates()
    {
        if (CanShowMatrixDates && SelectedMatrixRow?.Id is { } person && MatrixColumns.ElementAtOrDefault(SelectedMatrixColumn) is { } column)
        {
            (_personId, _personPlaceId) = (person, column.Place.Id);
            Show(PlacementInsightsPage.People);
            ShowsAllDates = true;
            BuildDates();
        }
    }

    // ----- Gaps -----

    [ObservableProperty]
    public partial IReadOnlyList<PlacementGapRow> GapRows { get; private set; } = [];

    [ObservableProperty]
    public partial string? GapsText { get; private set; }

    [ObservableProperty]
    public partial string? GapRecentTitle { get; private set; }

    [ObservableProperty]
    public partial string? GapOlderTitle { get; private set; }

    private void BuildGaps(PlacementInsights data)
    {
        var days = SelectedGap.Days;
        var window = new PlacementInsightsPeriod(data.Today.AddDays(-days), data.Today.AddDays(-1));
        GapsText = $"Active roster members each location may take, by their last saved date. All saved dates count, back to {LongDate(data.FirstDate!.Value, data.Today)}.";
        (GapRecentTitle, GapOlderTitle) = ($"Last {days} days", $"Over {days} days ago");
        var places = data.Places.Where(p => !p.IsHidden).ToArray();
        var active = data.People.Where(m => m.IsActive).ToArray();
        _gapPlaceId ??= places.FirstOrDefault(p => !data.IsClosedThroughout(p, window))?.Id;
        GapRows = places.Select(place =>
        {
            if (data.IsClosedThroughout(place, window))
            {
                return new PlacementGapRow(place.Id, place.Name, BrushOf(place.Id), [], [], [], active.Length, $"Closed for the last {days} days. Gaps are shown again when it opens.", null, false, days);
            }

            var people = active.Where(m => PlacementInsights.IsEligible(m, place)).Select(m => Last(data, m, data.Count(m.Id, place.Id, window).LastEver, days)).ToArray();
            var unresolved = data.CountUnresolved(place.Id, data.Period(PlacementInsightsPeriodKind.AllSaved)).Assignments;
            return new PlacementGapRow(
                place.Id, place.Name, BrushOf(place.Id),
                [.. people.Where(p => p.Recency == PlacementRecency.Recent)],
                [.. people.Where(p => p.Recency == PlacementRecency.Older)],
                [.. people.Where(p => p.Recency == PlacementRecency.None)],
                active.Length,
                null,
                unresolved == 0 ? null : $"{Plural(unresolved, "saved assignment")} here {(unresolved == 1 ? "has a name that isn't" : "have names that aren't")} on the roster, so someone may have been here more recently.",
                place.Id == _gapPlaceId,
                days);
        }).ToArray();
    }

    /// <summary>Opens one location's names; the one open before closes.</summary>
    [RelayCommand]
    private void ToggleGap(PlacementGapRow? row)
    {
        if (row is null || row.IsClosed)
        {
            return;
        }

        var opens = !row.IsExpanded;
        foreach (var other in GapRows)
        {
            other.IsExpanded = opens && other == row;
        }

        _gapPlaceId = opens ? row.Id : string.Empty;
    }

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

    private const string NotSeparated = "Not separated";

    private static IEnumerable<(string Title, AdmissionsRosterGroup? Group, AdmissionsRosterMember[] Members)> GroupList(PlacementInsights data) =>
    [
        ("Supervisor & Above", AdmissionsRosterGroup.SupervisorAndAbove, [.. data.People.Where(m => m is { IsActive: true, IsSupervisor: true })]),
        ("Team Lead", AdmissionsRosterGroup.TeamLead, [.. data.People.Where(m => m is { IsActive: true, IsSupervisor: false })]),
    ];

    private IEnumerable<PlacementInsightsGroup> Groups(PlacementInsights data, bool includeInactive)
    {
        foreach (var (title, group, members) in GroupList(data))
        {
            yield return new PlacementInsightsGroup(title, members, group);
        }

        // With one group chosen in the matrix, its inactive people stay in view under their own heading.
        var inactive = data.People.Where(m => !m.IsActive && (!IsMatrix || MatrixGroup is null || m.Group == MatrixGroup)).ToArray();
        if (includeInactive && inactive.Length > 0)
        {
            yield return new PlacementInsightsGroup("Inactive", inactive, IsMatrix ? MatrixGroup : null);
        }
    }

    private sealed record PlacementInsightsGroup(string Title, IReadOnlyList<AdmissionsRosterMember> Members, AdmissionsRosterGroup? Group)
    {
        public void Deconstruct(out string title, out IReadOnlyList<AdmissionsRosterMember> members) => (title, members) = (Title, Members);
    }

    private static string GroupName(AdmissionsRosterMember member) => member.IsSupervisor ? "Supervisor & Above" : "Team Lead";

    private static string PlaceName(PlacementInsightsPlace place) => place.IsHidden ? $"{place.Name} (hidden)" : place.Name;

    private IBrush? BrushOf(string placeId) => _brushes.GetValueOrDefault(placeId);

    private static bool Matches(string name, string search) =>
        search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(part => name.Contains(part, StringComparison.CurrentCultureIgnoreCase));

    private PlacementInsightsDetail Detail(
        string title, string? subtitle, string summary, IReadOnlyList<PlacementInsightsRow> rows, PlacementInsightsBuckets buckets, PlacementInsights data, PlacementInsightsPeriod period)
    {
        BarsText = $"Bars: dates placed each {buckets.Unit.ToString().ToLowerInvariant()}";
        // One scale for every person and location: the most dates with a placement any bar could have.
        var most = data.Frequency(null, null, buckets).DefaultIfEmpty(0).Max();
        return new PlacementInsightsDetail(title, subtitle, summary, rows, AxisLabels(buckets), Math.Max(1, most), PeriodText!);
    }

    private static string[] AxisLabels(PlacementInsightsBuckets buckets)
    {
        var labels = new string[buckets.Items.Count];
        for (var i = 0; i < labels.Length; i++)
        {
            var from = buckets.Items[i].From;
            var before = i == 0 ? (DateOnly?)null : buckets.Items[i - 1].From;
            labels[i] = buckets.Unit switch
            {
                PlacementInsightsBucketUnit.Week => before is { } b && b.Month != from.Month ? from.ToString("MMM", UnitedStates) : string.Empty,
                PlacementInsightsBucketUnit.Month => from.ToString("MMM", UnitedStates),
                _ => before is { } b && b.Year == from.Year ? string.Empty : from.ToString("yyyy", UnitedStates),
            };
        }

        return labels;
    }

    private PlacementInsightsRow Row(
        PlacementInsights data, string id, string name, IBrush? brush, PlacementInsightsCount count, IReadOnlyList<int> bars, string? reason, bool isInactive = false, bool isBreaker = false)
    {
        var recency = data.Recency(count.LastEver, RecentDays);
        var last = count.LastEver is { } date ? LongDate(date, data.Today) : "None saved";
        var ago = count.LastEver is { } d ? Ago(d, data.Today) : null;
        return new PlacementInsightsRow(id, name, brush, count.Dates, count.LastEver, bars, reason)
        {
            IsInactive = isInactive,
            IsBreaker = isBreaker,
            DatesText = count.Dates.ToString(UnitedStates),
            OpeningText = Number(count.Opening),
            ClosingText = Number(count.Closing),
            SplitText = Split(count, isBreaker || (IsLocations && _placeId == PlacementInsightsPlace.BreakerFloatId)),
            Recency = recency,
            LastText = last,
            AgoText = ago is null ? null : "· " + ago,
            AutomationName = $"{name}{(isInactive ? ", inactive" : string.Empty)}: "
                + (reason is not null && count.LastEver is null ? reason
                    : $"{reason ?? $"{Plural(count.Dates, "date")}, {Split(count, isBreaker)} in this period"}; {(ago is null ? "none saved" : $"last placed {last}, {ago}")}"),
        };
    }

    private static PlacementInsightsLastPlaced Last(PlacementInsights data, AdmissionsRosterMember member, DateOnly? last, int days)
    {
        var text = last is { } date ? LongDate(date, data.Today) : "None saved";
        var ago = last is { } d ? "· " + Ago(d, data.Today) : null;
        return new PlacementInsightsLastPlaced(member.DisplayName, last, text, ago, data.Recency(last, days), $"{member.DisplayName}, {(last is null ? "none saved" : $"last placed {text}")}");
    }

    private static string Shift(PlacementInsightsEntry entry, bool isBreaker) => (entry.Opening > 0, entry.Closing > 0) switch
    {
        (true, true) => isBreaker ? "AM, PM" : "Opening, Closing",
        (true, false) => isBreaker ? "AM" : "Opening",
        _ => isBreaker ? "PM" : "Closing",
    };

    private static string Split(PlacementInsightsCount count, bool isBreaker) =>
        isBreaker ? $"{count.Opening} AM, {count.Closing} PM" : $"{count.Opening} opening, {count.Closing} closing";

    private static string Number(int value) => value == 0 ? "–" : value.ToString(UnitedStates);

    private static string Plural(int count, string one, string? many = null) => count == 1 ? $"1 {one}" : $"{count.ToString("N0", UnitedStates)} {many ?? one + "s"}";

    private static string Span(PlacementInsightsPeriod period) => period.From.Year == period.To.Year
        ? $"{period.From.ToString("MMM d", UnitedStates)} – {period.To.ToString("MMM d", UnitedStates)}"
        : $"{period.From.ToString("MMM d, yyyy", UnitedStates)} – {period.To.ToString("MMM d, yyyy", UnitedStates)}";

    /// <summary>"Dec 20", with the year when it isn't this year's.</summary>
    private static string LongDate(DateOnly date, DateOnly today) => date.ToString(date.Year == today.Year ? "MMM d" : "MMM d, yyyy", UnitedStates);

    private static string WeekDate(DateOnly date, DateOnly today) => date.ToString(date.Year == today.Year ? "ddd, MMM d" : "ddd, MMM d, yyyy", UnitedStates);

    /// <summary>"Dec 20" or "Nov 9 ’25": a matrix cell has no room for more.</summary>
    private static string ShortDate(DateOnly date, DateOnly today) => date.ToString("MMM d", UnitedStates) + (date.Year == today.Year ? string.Empty : date.ToString(" ’yy", UnitedStates));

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
