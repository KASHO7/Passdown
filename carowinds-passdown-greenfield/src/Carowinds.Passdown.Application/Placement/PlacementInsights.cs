namespace Carowinds.Passdown.Application.Placement;

/// <summary>Phase 44B2 (spec §24A.15): the dates Insights counts. Always ends the day before today: only past plans count.</summary>
public enum PlacementInsightsPeriodKind
{
    Last30Days,
    Last90Days,
    ThisYear,
    AllSaved,
}

/// <summary>Both ends included. <see cref="IsEmpty"/> on January 1 for "This year".</summary>
public readonly record struct PlacementInsightsPeriod(DateOnly From, DateOnly To)
{
    public bool IsEmpty => From > To;

    public bool Contains(DateOnly date) => date >= From && date <= To;
}

/// <summary>How long ago someone was last placed somewhere. Says nothing about attendance, training or ability.</summary>
public enum PlacementRecency
{
    /// <summary>No saved placement before today.</summary>
    None,

    /// <summary>Within the given number of days before today.</summary>
    Recent,

    /// <summary>Longer ago than that.</summary>
    Older,
}

/// <summary>One date's fields for one person at one place. For Breaker / Float, <see cref="Opening"/> is AM and <see cref="Closing"/> is PM.</summary>
public readonly record struct PlacementInsightsEntry(DateOnly Date, int Opening, int Closing)
{
    public int Assignments => Opening + Closing;
}

/// <summary>
/// The counts of one selection. <see cref="Dates"/> counts a date once; <see cref="Assignments"/> counts every field.
/// Both are of the period; <see cref="LastEver"/> is of every saved date before today.
/// </summary>
public sealed record PlacementInsightsCount(int Dates, int Opening, int Closing, DateOnly? LastEver)
{
    public static PlacementInsightsCount Zero { get; } = new(0, 0, 0, null);

    public int Assignments => Opening + Closing;
}

/// <summary>
/// One location, or Breaker / Float. The four Breaker / Float fields never say which of the two someone was, so they are one
/// place and are never split (owner decision 2026-12-22).
/// </summary>
public sealed record PlacementInsightsPlace(string Id, string Name, bool IsHidden)
{
    /// <summary>Contains a character no location id has.</summary>
    public const string BreakerFloatId = "/breaker-float";

    public bool IsBreakerFloat => Id == BreakerFloatId;
}

/// <summary>A saved text that isn't the name of anyone on the roster. It counts for nobody and is never matched by likeness.</summary>
public sealed record PlacementInsightsUnresolvedName(string Key, string Text);

/// <summary>A run of days drawn as one bar.</summary>
public readonly record struct PlacementInsightsBucket(DateOnly From, DateOnly To);

public enum PlacementInsightsBucketUnit
{
    Week,
    Month,
    Quarter,
    Year,
}

/// <summary>The bars of a period: weeks while they fit, else the next larger unit that does.</summary>
public sealed record PlacementInsightsBuckets(PlacementInsightsBucketUnit Unit, IReadOnlyList<PlacementInsightsBucket> Items)
{
    public const int Most = 18;

    public static PlacementInsightsBuckets For(PlacementInsightsPeriod period)
    {
        if (period.IsEmpty)
        {
            return new PlacementInsightsBuckets(PlacementInsightsBucketUnit.Week, []);
        }

        foreach (var unit in new[] { PlacementInsightsBucketUnit.Week, PlacementInsightsBucketUnit.Month, PlacementInsightsBucketUnit.Quarter })
        {
            var items = Split(period, unit);
            if (items.Count <= Most)
            {
                return new PlacementInsightsBuckets(unit, items);
            }
        }

        var years = Split(period, PlacementInsightsBucketUnit.Year);
        return new PlacementInsightsBuckets(PlacementInsightsBucketUnit.Year, years);
    }

    /// <summary>Weeks end yesterday, so the last bar is always seven full days; the first may be shorter. Others follow the calendar.</summary>
    private static List<PlacementInsightsBucket> Split(PlacementInsightsPeriod period, PlacementInsightsBucketUnit unit)
    {
        var items = new List<PlacementInsightsBucket>();
        for (var to = period.To; ;)
        {
            var start = unit switch
            {
                PlacementInsightsBucketUnit.Week => to.DayNumber < 6 ? DateOnly.MinValue : to.AddDays(-6),
                PlacementInsightsBucketUnit.Month => new DateOnly(to.Year, to.Month, 1),
                PlacementInsightsBucketUnit.Quarter => new DateOnly(to.Year, ((to.Month - 1) / 3 * 3) + 1, 1),
                _ => new DateOnly(to.Year, 1, 1),
            };
            var from = start < period.From ? period.From : start;
            items.Add(new PlacementInsightsBucket(from, to));
            if (from <= period.From)
            {
                break;
            }

            to = from.AddDays(-1);
        }

        items.Reverse();
        return items;
    }
}

/// <summary>
/// Phase 44B2 (spec §24A.15): the one calculation behind People, Locations, Matrix and Gaps. Built from the saved placements, the
/// roster and the locations as they are now; it reads and changes nothing itself and keeps no result on disk.
/// <list type="bullet">
/// <item>Only dates before today count, and only what was planned.</item>
/// <item>A location set to Closed for the date isn't counted, even with names, like the roster panel.</item>
/// <item>A person is a roster entry with exactly that name (<see cref="AdmissionsRoster.Find"/>), whatever their group or active state is
/// today. Every other text is <see cref="PlacementInsightsUnresolvedName">unresolved</see>.</item>
/// <item>A name written twice in one field is one assignment.</item>
/// <item>Combined locations have one row in the saved placements, so they are one place here. Same-named locations that nobody
/// combined stay apart.</item>
/// </list>
/// </summary>
public sealed class PlacementInsights
{
    private const string UnresolvedPrefix = "/name:";

    private static readonly IReadOnlyList<PlacementInsightsEntry> Nothing = [];

    private readonly Dictionary<(string Subject, string Place), IReadOnlyList<PlacementInsightsEntry>> _entries;
    private readonly Dictionary<string, IReadOnlyList<PlacementInsightsEntry>> _bySubject;
    private readonly Dictionary<string, IReadOnlyList<PlacementInsightsEntry>> _byPlace;
    private readonly IReadOnlyList<PlacementInsightsEntry> _all;
    private readonly IReadOnlyDictionary<DateOnly, PlacementDay> _days;
    private readonly PlacementRuleSet _rules;

    private PlacementInsights(
        IReadOnlyDictionary<DateOnly, PlacementDay> days, AdmissionsRoster roster, IReadOnlyList<PlacementLocation> locations, PlacementRuleSet rules, DateOnly today)
    {
        (_days, _rules, Today) = (days, rules, today);
        var entries = new Dictionary<(string, string), Tally>();
        var bySubject = new Dictionary<string, Tally>(StringComparer.Ordinal);
        var byPlace = new Dictionary<string, Tally>(StringComparer.Ordinal);
        var all = new Tally();
        var unresolved = new Dictionary<string, PlacementInsightsUnresolvedName>(StringComparer.Ordinal);
        var subjects = new Dictionary<string, string>(StringComparer.Ordinal); // a text as saved -> who it is

        void Count(DateOnly date, string place, string text, bool isOpening)
        {
            var seen = (string?)null;
            HashSet<string>? several = null;
            foreach (var name in PlacementEligibility.Names(text))
            {
                if (!subjects.TryGetValue(name, out var subject))
                {
                    if (roster.Find(name) is { } member)
                    {
                        subject = member.Id;
                    }
                    else
                    {
                        subject = UnresolvedPrefix + AdmissionsRoster.Normalize(name);
                        unresolved.TryAdd(subject, new PlacementInsightsUnresolvedName(subject, AdmissionsRoster.Clean(name)));
                    }

                    subjects[name] = subject;
                }

                if (subject == seen || several?.Contains(subject) == true)
                {
                    continue;
                }

                if (seen is not null)
                {
                    (several ??= new HashSet<string>(StringComparer.Ordinal) { seen }).Add(subject);
                }

                seen ??= subject;
                Of(entries, (subject, place)).Add(date, isOpening);
                Of(bySubject, subject).Add(date, isOpening);
                Of(byPlace, place).Add(date, isOpening);
                all.Add(date, isOpening);
            }
        }

        foreach (var (date, day) in days.Where(d => d.Key < today).OrderBy(d => d.Key))
        {
            foreach (var assignment in day.Assignments)
            {
                if (!assignment.IsClosed)
                {
                    Count(date, assignment.LocationId, assignment.Open, isOpening: true);
                    Count(date, assignment.LocationId, assignment.Close, isOpening: false);
                }
            }

            for (var slot = 0; slot < day.Breakers.Count; slot++)
            {
                Count(date, PlacementInsightsPlace.BreakerFloatId, day.Breakers[slot], isOpening: slot < 2);
            }
        }

        _entries = entries.ToDictionary(e => e.Key, e => e.Value.Items);
        _bySubject = bySubject.ToDictionary(e => e.Key, e => e.Value.Items, StringComparer.Ordinal);
        _byPlace = byPlace.ToDictionary(e => e.Key, e => e.Value.Items, StringComparer.Ordinal);
        _all = all.Items;
        People = roster.Members;
        Unresolved = unresolved.Values.OrderBy(u => u.Text, StringComparer.CurrentCultureIgnoreCase).ToArray();

        // The list's own order; hidden locations with history follow, then ids the list doesn't have (never dropped silently).
        var listed = locations.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        Places =
        [
            .. locations.Where(l => !l.IsHidden).Select(l => new PlacementInsightsPlace(l.Id, l.Name, false)),
            .. locations.Where(l => l.IsHidden && _byPlace.ContainsKey(l.Id)).Select(l => new PlacementInsightsPlace(l.Id, l.Name, true)),
            .. _byPlace.Keys.Where(id => id != PlacementInsightsPlace.BreakerFloatId && !listed.Contains(id)).Order(StringComparer.Ordinal)
                .Select(id => new PlacementInsightsPlace(id, $"Unlisted location ({id})", true)),
        ];
    }

    public static PlacementInsights Create(
        IReadOnlyDictionary<DateOnly, PlacementDay> days, AdmissionsRoster roster, IReadOnlyList<PlacementLocation> locations, PlacementRuleSet rules, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(days);
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(rules);
        return new PlacementInsights(days, roster, locations, rules, today);
    }

    public DateOnly Today { get; }

    /// <summary>Everyone on the roster, active or not, by name.</summary>
    public IReadOnlyList<AdmissionsRosterMember> People { get; }

    /// <summary>Every location with a place in the views, without Breaker / Float.</summary>
    public IReadOnlyList<PlacementInsightsPlace> Places { get; }

    public static PlacementInsightsPlace BreakerFloat { get; } = new(PlacementInsightsPlace.BreakerFloatId, "Breaker / Float", false);

    /// <summary>Saved texts that aren't on the roster, over all dates before today, by text.</summary>
    public IReadOnlyList<PlacementInsightsUnresolvedName> Unresolved { get; }

    /// <summary>The earliest date with a placement before today, or null.</summary>
    public DateOnly? FirstDate => _all.Count == 0 ? null : _all[0].Date;

    public PlacementInsightsPeriod Period(PlacementInsightsPeriodKind kind)
    {
        var to = Today.AddDays(-1);
        return new PlacementInsightsPeriod(
            kind switch
            {
                PlacementInsightsPeriodKind.Last30Days => Today.AddDays(-30),
                PlacementInsightsPeriodKind.Last90Days => Today.AddDays(-90),
                PlacementInsightsPeriodKind.ThisYear => new DateOnly(Today.Year, 1, 1),
                _ => FirstDate ?? to,
            },
            to);
    }

    /// <summary>The entries of a person (or unresolved name) at a place, or everywhere (null), oldest first, over all dates before today.</summary>
    public IReadOnlyList<PlacementInsightsEntry> Entries(string? subject, string? place) => (subject, place) switch
    {
        (null, null) => _all,
        (null, _) => _byPlace.GetValueOrDefault(place, Nothing),
        (_, null) => _bySubject.GetValueOrDefault(subject, Nothing),
        _ => _entries.GetValueOrDefault((subject, place), Nothing),
    };

    /// <summary>The entries inside the period, oldest first.</summary>
    public IReadOnlyList<PlacementInsightsEntry> Entries(string? subject, string? place, PlacementInsightsPeriod period)
    {
        var entries = Entries(subject, place);
        var (from, to) = Range(entries, period);
        return from == 0 && to == entries.Count ? entries : entries.Skip(from).Take(to - from).ToArray();
    }

    public PlacementInsightsCount Count(string? subject, string? place, PlacementInsightsPeriod period)
    {
        var entries = Entries(subject, place);
        if (entries.Count == 0)
        {
            return PlacementInsightsCount.Zero;
        }

        var (from, to) = Range(entries, period);
        int opening = 0, closing = 0;
        for (var i = from; i < to; i++)
        {
            opening += entries[i].Opening;
            closing += entries[i].Closing;
        }

        return new PlacementInsightsCount(to - from, opening, closing, entries[^1].Date);
    }

    /// <summary>What <see cref="Unresolved"/> names have at a place, or everywhere (null), together.</summary>
    public PlacementInsightsCount CountUnresolved(string? place, PlacementInsightsPeriod period)
    {
        var dates = new HashSet<DateOnly>();
        int opening = 0, closing = 0;
        DateOnly? last = null;
        foreach (var name in Unresolved)
        {
            var entries = Entries(name.Key, place);
            if (entries.Count == 0)
            {
                continue;
            }

            last = last is { } l && l > entries[^1].Date ? l : entries[^1].Date;
            var (from, to) = Range(entries, period);
            for (var i = from; i < to; i++)
            {
                dates.Add(entries[i].Date);
                opening += entries[i].Opening;
                closing += entries[i].Closing;
            }
        }

        return new PlacementInsightsCount(dates.Count, opening, closing, last);
    }

    /// <summary>The number of dates in each bar.</summary>
    public IReadOnlyList<int> Frequency(string? subject, string? place, PlacementInsightsBuckets buckets)
    {
        ArgumentNullException.ThrowIfNull(buckets);
        return Frequency(Entries(subject, place).Select(e => e.Date), buckets);
    }

    /// <summary>The same for all <see cref="Unresolved"/> names together; a date several of them have is one date.</summary>
    public IReadOnlyList<int> FrequencyUnresolved(string? place, PlacementInsightsBuckets buckets)
    {
        ArgumentNullException.ThrowIfNull(buckets);
        return Frequency(Unresolved.SelectMany(u => Entries(u.Key, place)).Select(e => e.Date).Distinct(), buckets);
    }

    private static int[] Frequency(IEnumerable<DateOnly> dates, PlacementInsightsBuckets buckets)
    {
        var counts = new int[buckets.Items.Count];
        foreach (var date in dates)
        {
            for (var i = counts.Length - 1; i >= 0; i--)
            {
                if (date >= buckets.Items[i].From)
                {
                    counts[i] += date <= buckets.Items[i].To ? 1 : 0;
                    break;
                }
            }
        }

        return counts;
    }

    /// <summary>Whether a last date lies within the <paramref name="days"/> days before today.</summary>
    public PlacementRecency Recency(DateOnly? last, int days) =>
        last is not { } date ? PlacementRecency.None : date >= Today.AddDays(-days) ? PlacementRecency.Recent : PlacementRecency.Older;

    /// <summary>Whether the present rules let this person be placed there at all. History is shown either way.</summary>
    public static bool IsEligible(AdmissionsRosterMember member, PlacementInsightsPlace place)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(place);
        return !PlacementEligibility.IsRestricted(place.Id) || member.IsSupervisor;
    }

    /// <summary>
    /// True when nobody was placed there and the location was closed, by its rule or the date's own choice, on every date of the
    /// period that has a placement. A rule that depends on the park's hours is never taken for closed: the hours aren't looked up here.
    /// </summary>
    public bool IsClosedThroughout(PlacementInsightsPlace place, PlacementInsightsPeriod period)
    {
        ArgumentNullException.ThrowIfNull(place);
        if (place.IsBreakerFloat || Count(null, place.Id, period).Dates > 0)
        {
            return false;
        }

        var dates = Entries(null, null, period);
        return dates.Count > 0 && dates.All(e =>
            PlacementLocationRuleEvaluator.Evaluate(place.Id, e.Date, PlacementParkDay.NotChecked, _rules, _days[e.Date].For(place.Id)?.IsClosed ?? false).IsClosed);
    }

    private static Tally Of<TKey>(Dictionary<TKey, Tally> tallies, TKey key)
        where TKey : notnull
    {
        if (!tallies.TryGetValue(key, out var tally))
        {
            tallies[key] = tally = new Tally();
        }

        return tally;
    }

    /// <summary>The part of a list, sorted by date, that lies inside the period: [from, to).</summary>
    private static (int From, int To) Range(IReadOnlyList<PlacementInsightsEntry> entries, PlacementInsightsPeriod period)
    {
        if (period.IsEmpty)
        {
            return (0, 0);
        }

        return (First(entries, period.From), First(entries, period.To.AddDays(1)));

        static int First(IReadOnlyList<PlacementInsightsEntry> entries, DateOnly date)
        {
            int low = 0, high = entries.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                (low, high) = entries[middle].Date < date ? (middle + 1, high) : (low, middle);
            }

            return low;
        }
    }

    /// <summary>One line for each date; dates arrive in order.</summary>
    private sealed class Tally
    {
        private readonly List<PlacementInsightsEntry> _items = [];

        public IReadOnlyList<PlacementInsightsEntry> Items => _items;

        public void Add(DateOnly date, bool isOpening)
        {
            if (_items.Count == 0 || _items[^1].Date != date)
            {
                _items.Add(new PlacementInsightsEntry(date, 0, 0));
            }

            var item = _items[^1];
            _items[^1] = isOpening ? item with { Opening = item.Opening + 1 } : item with { Closing = item.Closing + 1 };
        }
    }
}
