namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>Phase 43D2B: the saved contents of the three local Placement files.</summary>
public sealed record PlacementSyncLocal(
    IReadOnlyList<PlacementLocation> Locations,
    IReadOnlyDictionary<DateOnly, PlacementDay> Days,
    PlacementRuleSet Rules,
    AdmissionsRoster Roster)
{
    /// <summary>What a computer where nothing was ever saved shows. These values were chosen by nobody, so any choice made anywhere goes before them.</summary>
    public static PlacementSyncLocal Defaults { get; } = new(PlacementDefaults.Locations, new Dictionary<DateOnly, PlacementDay>(), PlacementRuleSet.Defaults, AdmissionsRoster.Empty);
}

/// <summary>
/// Phase 43D2B (approved design §7.5): which shared id stands for a local one. Only ids that could mean something else on another
/// computer ("custom-1") are listed; every other id is shared as it is. Phase 43D3A: an id always stands for this computer's own original
/// location; that two are one place is a decision in the records (<see cref="PlacementSyncPlaces"/>), never a change of this table.
/// </summary>
public sealed class PlacementSyncIds
{
    private readonly Dictionary<string, string> _toShared;
    private readonly Dictionary<string, string> _toLocal;

    public PlacementSyncIds(IEnumerable<KeyValuePair<string, string>> localToShared)
    {
        _toShared = new Dictionary<string, string>(localToShared, StringComparer.Ordinal);
        _toLocal = _toShared.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, string> Table => _toShared;

    public string ToShared(string localId) => _toShared.GetValueOrDefault(localId, localId);

    public string ToLocal(string sharedId) => _toLocal.GetValueOrDefault(sharedId, sharedId);

    /// <summary>This table with every old-style id in <paramref name="local"/> that is not in it yet.</summary>
    public PlacementSyncIds Including(PlacementSyncLocal local, string computer)
    {
        ArgumentNullException.ThrowIfNull(local);
        var missing = local.Locations.Select(l => l.Id)
            .Concat(local.Days.Values.SelectMany(d => d.Assignments).Select(a => a.LocationId))
            .Concat(local.Rules.Locations.Select(l => l.LocationId))
            .Concat(local.Rules.Exceptions.SelectMany(e => new[] { e.Id, e.LocationId }))
            .Where(id => PlacementSyncKeys.IsLocalOnlyId(id) && !_toShared.ContainsKey(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return missing.Length == 0 ? this : new PlacementSyncIds(_toShared.Concat(missing.Select(id => KeyValuePair.Create(id, PlacementSyncKeys.SharedId(id, computer)))));
    }
}

/// <summary>Phase 43D2B: a received value to write into a local file, if the file still has <paramref name="Expected"/> (null: the entry isn't there).</summary>
public sealed record PlacementSyncChange(string Key, string? Expected, string Value);

/// <summary>
/// Phase 43D2B: translates between the local files and synchronized fields. Pure. Writing is always "this field, if it still has that
/// value": anything the user saved after it was read is left alone and looked at again next time.
/// </summary>
public static class PlacementSyncProjection
{
    /// <summary>Every field the local files have a value for. <paramref name="unusable"/> has the fields whose value can't be shared as it is; they are left alone, never taken for empty.</summary>
    public static Dictionary<string, string> Project(PlacementSyncLocal local, PlacementSyncIds ids, out IReadOnlySet<string> unusable)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(ids);
        var into = new Target();
        Locations(local.Locations, ids, into);
        foreach (var (date, day) in local.Days)
        {
            Day(date, day, ids, into);
        }

        Rules(local.Rules, ids, into);
        Roster(local.Roster, into);
        unusable = into.Unusable;
        return into.Values;
    }

    public static (IReadOnlyList<PlacementLocation> Locations, IReadOnlyList<PlacementSyncChange> Applied) ApplyLocations(
        IReadOnlyList<PlacementLocation> saved, IReadOnlyList<PlacementSyncChange> changes, PlacementSyncIds ids)
    {
        var now = new Target();
        Locations(saved, ids, now);
        var result = saved.ToList();
        var applied = new List<PlacementSyncChange>();
        foreach (var group in changes.Where(c => c.Key != PlacementSyncKeys.Order).GroupBy(c => ids.ToLocal(c.Key.Split('/')[1])))
        {
            var index = result.FindIndex(l => l.Id == group.Key);
            var location = index < 0 ? new PlacementLocation(group.Key, string.Empty) : result[index];
            foreach (var change in group.Where(c => Still(now, c)))
            {
                location = change.Key.EndsWith("/name", StringComparison.Ordinal) ? location with { Name = change.Value } : location with { IsHidden = change.Value == PlacementSyncKeys.Hidden };
                applied.Add(change);
            }

            if (index >= 0)
            {
                result[index] = location;
            }
            else if (location.Name.Length > 0)
            {
                result.Add(location);
            }
        }

        if (changes.FirstOrDefault(c => c.Key == PlacementSyncKeys.Order) is { } order && Still(now, order))
        {
            var wanted = order.Value.Split(' ').Select(ids.ToLocal).ToList();
            var arranged = wanted.Select(id => result.Find(l => l.Id == id)).OfType<PlacementLocation>().ToList();
            for (var i = 0; i < result.Count; i++)
            {
                if (!arranged.Contains(result[i]))
                {
                    arranged.Insert(i == 0 ? 0 : arranged.IndexOf(result[i - 1]) + 1, result[i]); // never loses one
                }
            }

            result = arranged;
            applied.Add(order);
        }

        return (result, applied);
    }

    /// <summary>
    /// Phase 43D3A: one row for the originals of a combined location. Null, and nothing changes, unless the file still has exactly what
    /// was read: something saved meanwhile is never moved or dropped unseen.
    /// </summary>
    public static (IReadOnlyList<PlacementLocation> Locations, IReadOnlyDictionary<DateOnly, PlacementDay> ChangedDays)? CombineRows(
        IReadOnlyList<PlacementLocation> locations, IReadOnlyDictionary<DateOnly, PlacementDay> days, PlacementSyncCombine combine, PlacementSyncIds ids)
    {
        ArgumentNullException.ThrowIfNull(combine);
        var now = new Target();
        Locations(locations, ids, now);
        foreach (var (date, day) in days)
        {
            Day(date, day, ids, now);
        }

        if (!IsAsExpected(now, combine, isInRulesFile: false))
        {
            return null;
        }

        var row = ids.ToLocal(combine.Row);
        var others = combine.Others.Select(ids.ToLocal).ToHashSet(StringComparer.Ordinal);
        var kept = locations.Where(l => !others.Contains(l.Id)).Select(l => l.Id != row ? l : l with
        {
            Name = combine.Values.GetValueOrDefault(PlacementSyncKeys.Place(combine.Row, "name"), l.Name),
            IsHidden = combine.Values.GetValueOrDefault(PlacementSyncKeys.Place(combine.Row, "visible")) is { } visible ? visible == PlacementSyncKeys.Hidden : l.IsHidden,
        }).ToArray();
        var dates = days.Where(d => d.Value.Assignments.Any(a => a.LocationId == row || others.Contains(a.LocationId))).Select(d => d.Key)
            .Concat(combine.Values.Keys.Where(k => k.StartsWith("day/", StringComparison.Ordinal)).Select(k => PlacementSyncKeys.TryDay(k, out var date, out _, out _, out _) ? date : default)).Distinct();
        var changed = new Dictionary<DateOnly, PlacementDay>();
        foreach (var date in dates)
        {
            var day = days.GetValueOrDefault(date) ?? PlacementDay.Empty;
            var moved = day.With(new[] { PlacementField.Open(row), PlacementField.Close(row), PlacementField.Closed(row) }
                .Select(f => (f, combine.Values.GetValueOrDefault(PlacementSyncKeys.Day(date, f, combine.Row), string.Empty))));
            changed[date] = new PlacementDay([.. moved.Assignments.Where(a => !others.Contains(a.LocationId))], moved.Breakers);
        }

        return (kept, changed);
    }

    /// <summary>The same for the rules file: the rule, colour and date choices. Date ranges are all kept; they only name the remaining row.</summary>
    public static PlacementRuleSet? CombineRows(PlacementRuleSet rules, PlacementSyncCombine combine, PlacementSyncIds ids, DateTimeOffset time)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(combine);
        var now = new Target();
        Rules(rules, ids, now);
        if (!IsAsExpected(now, combine, isInRulesFile: true))
        {
            return null;
        }

        var row = ids.ToLocal(combine.Row);
        var others = combine.Others.Select(ids.ToLocal).ToHashSet(StringComparer.Ordinal);
        if (!rules.Locations.Any(l => others.Contains(l.LocationId)) && !rules.Exceptions.Any(e => others.Contains(e.LocationId))
            && combine.Values.Where(v => PlacementSyncKeys.IsInRulesFile(v.Key)).All(v => now.Values.GetValueOrDefault(v.Key) == v.Value))
        {
            return rules;
        }

        var result = rules with
        {
            Locations = [.. rules.Locations.Where(l => !others.Contains(l.LocationId))],
            Exceptions = [.. rules.Exceptions.Where(e => !e.IsSingleDate || (e.LocationId != row && !others.Contains(e.LocationId))).Select(e => others.Contains(e.LocationId) ? e with { LocationId = row } : e)],
        };
        foreach (var (key, value) in combine.Values.Where(v => PlacementSyncKeys.IsInRulesFile(v.Key)))
        {
            result = key.Split('/') switch
            {
                ["rule", _] when PlacementSyncText.TryRule(value, out var versions) => result.WithLocation(new PlacementLocationSettings(row, result.For(row)?.ColorHex, versions)),
                ["place", ..] => result.WithColor(row, value),
                ["choice", _, var on] when PlacementSyncKeys.TryDate(on, out var date) => result.WithException(
                    rules.Exceptions.Where(e => e.IsSingleDate && e.From == date && e.LocationId == row && e.State.ToString() == value).OrderByDescending(e => e.CreatedAt).FirstOrDefault()
                    ?? new PlacementLocationException(PlacementRuleSet.NewExceptionId(), row, date, date, Enum.Parse<PlacementExceptionState>(value), time)),
                _ => result,
            };
        }

        return result.For(row) is { Versions.Count: > 0 } left && !combine.Values.ContainsKey(PlacementSyncKeys.Rule(combine.Row))
            ? result.WithLocation(new PlacementLocationSettings(row, left.ColorHex, [])) : result;
    }

    private static bool IsAsExpected(Target now, PlacementSyncCombine combine, bool isInRulesFile)
    {
        bool Belongs(string key) => PlacementSyncKeys.IsInRulesFile(key) == isInRulesFile && PlacementSyncKeys.PlaceOf(key) is { } place && (place == combine.Row || combine.Others.Contains(place));
        return !now.Unusable.Any(Belongs) && now.Values.Count(v => Belongs(v.Key)) == combine.Expected.Count(v => Belongs(v.Key))
            && combine.Expected.Where(v => Belongs(v.Key)).All(v => now.Values.GetValueOrDefault(v.Key) == v.Value);
    }

    /// <summary>One date's fields. A name for a place that isn't in <paramref name="places"/> is left for later.</summary>
    public static (PlacementDay Day, IReadOnlyList<PlacementSyncChange> Applied) ApplyDay(
        DateOnly date, PlacementDay saved, IEnumerable<PlacementSyncChange> changes, PlacementSyncIds ids, IReadOnlySet<string> places)
    {
        var applied = new List<PlacementSyncChange>();
        var values = new List<(PlacementField, string)>();
        foreach (var change in changes)
        {
            if (!PlacementSyncKeys.TryDay(change.Key, out var on, out var place, out var kind, out var slot) || on != date)
            {
                continue;
            }

            var field = new PlacementField(kind, place is null ? string.Empty : ids.ToLocal(place), slot);
            if ((place is null || places.Contains(field.LocationId)) && saved.Value(field) == (change.Expected ?? string.Empty))
            {
                values.Add((field, change.Value));
                applied.Add(change);
            }
        }

        return (values.Count == 0 ? saved : saved.With(values), applied);
    }

    public static (PlacementRuleSet Rules, IReadOnlyList<PlacementSyncChange> Applied) ApplyRules(
        PlacementRuleSet saved, IReadOnlyList<PlacementSyncChange> changes, PlacementSyncIds ids, DateTimeOffset now)
    {
        var current = new Target();
        Rules(saved, ids, current);
        var rules = saved;
        var applied = new List<PlacementSyncChange>();
        foreach (var change in changes.Where(c => Still(current, c)))
        {
            var parts = change.Key.Split('/');
            var id = ids.ToLocal(parts[1]);
            switch (parts[0])
            {
                case "rule" when PlacementSyncText.TryRule(change.Value, out var versions):
                    rules = rules.WithLocation(new PlacementLocationSettings(id, rules.For(id)?.ColorHex, versions));
                    break;
                case "place":
                    rules = rules.WithColor(id, change.Value);
                    break;
                case "choice" when PlacementSyncKeys.TryDate(parts[2], out var date):
                    rules = rules with { Exceptions = [.. rules.Exceptions.Where(e => !(e.LocationId == id && e.IsSingleDate && e.From == date))] };
                    if (change.Value.Length > 0)
                    {
                        rules = rules.WithException(new PlacementLocationException(PlacementRuleSet.NewExceptionId(), id, date, date, Enum.Parse<PlacementExceptionState>(change.Value), now));
                    }

                    break;
                case "range" when change.Value.Length == 0:
                    rules = rules.WithoutException(id);
                    break;
                case "range" when PlacementSyncText.TryRange(change.Value, out var range):
                    rules = rules.WithException(range with { Id = id, LocationId = ids.ToLocal(range.LocationId) });
                    break;
                default:
                    continue;
            }

            applied.Add(change);
        }

        return (rules, applied);
    }

    /// <summary>
    /// A change that would give two people one name is left out (the roster never holds that), as is any other change to a person whose
    /// entry can't be completed.
    /// </summary>
    public static (AdmissionsRoster Roster, IReadOnlyList<PlacementSyncChange> Applied) ApplyRoster(AdmissionsRoster saved, IReadOnlyList<PlacementSyncChange> changes)
    {
        var current = new Target();
        Roster(saved, current);
        var left = changes.Where(c => Still(current, c)).ToList();
        while (true)
        {
            var members = saved.Members.ToDictionary(m => m.Id, StringComparer.Ordinal);
            foreach (var group in left.GroupBy(c => c.Key.Split('/')[1]).ToArray())
            {
                var isNew = !members.TryGetValue(group.Key, out var member);
                var values = group.ToDictionary(c => c.Key.Split('/')[2], c => c.Value);
                if (isNew && values.Count < 3)
                {
                    left.RemoveAll(c => group.Contains(c));
                    continue;
                }

                member ??= new AdmissionsRosterMember(group.Key, string.Empty, default, true);
                members[group.Key] = new AdmissionsRosterMember(
                    group.Key,
                    values.GetValueOrDefault("name", member.DisplayName),
                    values.TryGetValue("role", out var role) ? Enum.Parse<AdmissionsRosterGroup>(role) : member.Group,
                    values.TryGetValue("active", out var active) ? active == PlacementSyncKeys.Active : member.IsActive);
            }

            var twice = members.Values.GroupBy(m => AdmissionsRoster.Normalize(m.DisplayName)).Where(g => g.Count() > 1).SelectMany(g => g).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            var blocked = left.Where(c => c.Key.EndsWith("/name", StringComparison.Ordinal) && twice.Contains(c.Key.Split('/')[1])).ToArray();
            if (blocked.Length == 0)
            {
                return (left.Count == 0 ? saved : new AdmissionsRoster(members.Values), left);
            }

            left = [.. left.Except(blocked)]; // a new person without a name drops out on the next round
        }
    }

    /// <summary>The local value as fields have it: an entry that can be empty is empty when it isn't there.</summary>
    internal static string? ValueOf(IReadOnlyDictionary<string, string> local, string key) =>
        local.TryGetValue(key, out var value) ? value : PlacementSyncKeys.CanBeEmpty(key) ? string.Empty : null;

    private static bool Still(Target now, PlacementSyncChange change) => ValueOf(now.Values, change.Key) == change.Expected;

    private static void Locations(IReadOnlyList<PlacementLocation> locations, PlacementSyncIds ids, Target into)
    {
        foreach (var location in locations)
        {
            var id = ids.ToShared(location.Id);
            into.Add(PlacementSyncKeys.Place(id, "name"), location.Name.Trim());
            into.Add(PlacementSyncKeys.Place(id, "visible"), location.IsHidden ? PlacementSyncKeys.Hidden : PlacementSyncKeys.Visible);
        }

        into.Add(PlacementSyncKeys.Order, string.Join(' ', locations.Select(l => ids.ToShared(l.Id))));
    }

    private static void Day(DateOnly date, PlacementDay day, PlacementSyncIds ids, Target into)
    {
        foreach (var assignment in day.Assignments)
        {
            var id = ids.ToShared(assignment.LocationId);
            into.AddText(PlacementSyncKeys.Day(date, PlacementField.Open(id), id), assignment.Open.Trim());
            into.AddText(PlacementSyncKeys.Day(date, PlacementField.Close(id), id), assignment.Close.Trim());
            into.AddText(PlacementSyncKeys.Day(date, PlacementField.Closed(id), id), assignment.IsClosed ? PlacementDay.ClosedValue : string.Empty);
        }

        for (var slot = 0; slot < PlacementDay.BreakerSlotCount; slot++)
        {
            into.AddText(PlacementSyncKeys.Day(date, PlacementField.Breaker(slot), string.Empty), day.Breakers[slot]);
        }
    }

    private static void Rules(PlacementRuleSet rules, PlacementSyncIds ids, Target into)
    {
        foreach (var location in rules.Locations)
        {
            var id = ids.ToShared(location.LocationId);
            into.AddText(PlacementSyncKeys.Rule(id), PlacementSyncText.Rule(location.Versions));
            into.AddText(PlacementSyncKeys.Place(id, "color"), location.ColorHex ?? string.Empty);
        }

        // Of several choices for one date the newest decides (PlacementLocationRuleEvaluator).
        foreach (var choice in rules.Exceptions.Where(e => e.IsSingleDate).GroupBy(e => (e.LocationId, e.From)))
        {
            var current = choice.OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id, StringComparer.Ordinal).First();
            into.Add(PlacementSyncKeys.Choice(ids.ToShared(current.LocationId), current.From), current.State.ToString());
        }

        foreach (var range in rules.Exceptions.Where(e => !e.IsSingleDate))
        {
            into.Add(PlacementSyncKeys.Range(ids.ToShared(range.Id)), PlacementSyncText.Range(range, ids.ToShared(range.LocationId)));
        }
    }

    private static void Roster(AdmissionsRoster roster, Target into)
    {
        foreach (var member in roster.Members)
        {
            into.Add(PlacementSyncKeys.Person(member.Id, "name"), member.DisplayName);
            into.Add(PlacementSyncKeys.Person(member.Id, "role"), member.Group.ToString());
            into.Add(PlacementSyncKeys.Person(member.Id, "active"), member.IsActive ? PlacementSyncKeys.Active : PlacementSyncKeys.Inactive);
        }
    }

    private sealed class Target
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Unusable { get; } = new(StringComparer.Ordinal);

        public void AddText(string key, string value)
        {
            if (value.Length > 0)
            {
                Add(key, value);
            }
        }

        public void Add(string key, string value)
        {
            if (PlacementSyncKeys.IsValid(key, value))
            {
                Values[key] = value;
            }
            else
            {
                Unusable.Add(key);
            }
        }
    }
}
