using System.Security.Cryptography;
using System.Text;

namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>What looking for local edits found. Nothing is kept until the caller decides to.</summary>
/// <param name="Edits">Fields the user changed here since the last time.</param>
/// <param name="ReplacedDates">Dates on which a saved value was cleared or replaced.</param>
public sealed record PlacementSyncCapture(IReadOnlyList<string> Edits, int ReplacedDates);

/// <summary>What to write into the local files now, and what has to wait.</summary>
/// <param name="Waiting">Received values whose location or person isn't complete yet.</param>
/// <param name="Held">Received values for fields with an unsaved local entry.</param>
/// <param name="ReplacedDates">Dates on which a saved value would be cleared or replaced.</param>
/// <param name="Combine">Phase 43D3A: combined locations that still have several rows in the local files.</param>
public sealed record PlacementSyncPlan(IReadOnlyList<PlacementSyncChange> Changes, int Waiting, int Held, int ReplacedDates, IReadOnlyList<PlacementSyncCombine> Combine);

/// <summary>
/// Phase 43D2B: all synchronized fields as one computer knows them, and the whole rule set over them — finding local edits, taking in
/// other computers' values, conflicts, decisions and what to write locally. Pure: no files, no clock, no network.
/// </summary>
public sealed partial class PlacementSyncRecords
{
    private static readonly Dictionary<string, string> Defaults = PlacementSyncProjection.Project(PlacementSyncLocal.Defaults, new PlacementSyncIds([]), out _);

    private readonly Dictionary<string, PlacementSyncField> _fields;

    public PlacementSyncRecords(IEnumerable<KeyValuePair<string, PlacementSyncField>>? fields = null) =>
        _fields = new Dictionary<string, PlacementSyncField>(fields ?? [], StringComparer.Ordinal);

    public IReadOnlyDictionary<string, PlacementSyncField> Fields => _fields;

    /// <summary>The parts (months, setup) with a field that changed since these records were created.</summary>
    public HashSet<string> ChangedParts { get; } = new(StringComparer.Ordinal);

    /// <summary>Fields the user decided on in this pass: replacing a name there is what they asked for, not an unusual change.</summary>
    private readonly HashSet<string> _decided = new(StringComparer.Ordinal);

    private PlacementSyncPlaces? _places;

    /// <summary>Which locations are one, by the decisions in these records.</summary>
    public PlacementSyncPlaces Places => _places ??= new PlacementSyncPlaces(_fields.Where(f => PlacementSyncKeys.IsSameAs(f.Key))
        .OrderBy(f => f.Key, StringComparer.Ordinal).SelectMany(f => f.Value.Values.Select(v => (f.Key.Split('/')[1], v.Value))));

    public PlacementSyncRecords Copy()
    {
        var copy = new PlacementSyncRecords(_fields);
        copy.ChangedParts.UnionWith(ChangedParts);
        return copy;
    }

    /// <summary>
    /// Approved design §7.3 step 2: a field whose local value is not the one last seen here is an edit, and gets <paramref name="number"/>.
    /// It takes into account only what this computer had shown: the value it replaced, and a conflict the user was shown.
    /// </summary>
    public PlacementSyncCapture Capture(IReadOnlyDictionary<string, string> local, IReadOnlySet<string> unusable, string computer, long number)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(unusable);
        var edits = new List<string>();
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        var rows = new Rows(Places, local);
        var emptied = _fields.Where(f => f.Value.Shown is { Value.Length: > 0 } && PlacementSyncKeys.CanBeEmpty(f.Key) && !local.ContainsKey(f.Key))
            .Select(f => rows.RowOf(f.Key)).OfType<string>().Where(k => !local.ContainsKey(k)).Distinct(StringComparer.Ordinal).Select(k => KeyValuePair.Create(k, string.Empty)).ToArray();
        foreach (var (key, text) in local.Concat(emptied))
        {
            if (unusable.Contains(key) || (key == PlacementSyncKeys.Order && IsKnownOrder(text)))
            {
                continue;
            }

            // Every original this row stands for. One, except for a combined location.
            var keys = rows.Shows(key);
            var value = AsRecorded(key, text);
            if (keys.Any(k => Get(k).Shown?.Value == value))
            {
                continue;
            }

            // What the row had: its own value first. An original that showed something else (a stop while rows were being combined) was
            // not what this edit replaced.
            var before = keys.Select(k => Get(k).Shown).FirstOrDefault(v => v is not null);
            var seen = keys.Where(k => before is not null && Get(k).Shown?.Value == before.Value).ToArray();
            if (keys.Any(k => Get(k).Find(value) is not null) && seen.All(k => Get(k).Find(value) is { } known && known.Seen.Includes(Get(k).Shown!.Seen)))
            {
                foreach (var k in keys.Where(k => Get(k).Find(value) is not null))
                {
                    Set(k, Get(k) with { Shown = Get(k).Find(value) }); // a received value that was written but not yet recorded, or the same choice
                }

                continue;
            }

            if (before is null && keys.Count == 1 && Defaults.GetValueOrDefault(key) == value)
            {
                var untouched = new PlacementSyncValue(value, PlacementSyncVersion.None);
                Set(key, Get(key).Merge([untouched]) with { Shown = untouched });
                continue;
            }

            edits.Add(key);
            if (before is { Value.Length: > 0 } && key.StartsWith("day/", StringComparison.Ordinal))
            {
                replaced.Add(key[4..14]);
            }

            // Recorded for every original whose value was replaced, each with its own version, so none can bring the older value back.
            var isAutomatic = PlacementSyncKeys.IsAutomatic(key);
            foreach (var k in keys.Where(k => k == key || seen.Contains(k) || Get(k).Reviewed is not null || (isAutomatic && Get(k).Values.Count > 0)))
            {
                var field = Get(k);
                var known = (seen.Contains(k) ? field.Shown!.Seen : PlacementSyncVersion.None)
                    .Combine(isAutomatic ? field.SeenByAll : field.Reviewed ?? PlacementSyncVersion.None).With(computer, number);
                var edited = field.Merge([new PlacementSyncValue(value, known, Related(local, key))]);
                Set(k, edited with { Shown = edited.Find(value), Reviewed = null });
            }
        }

        return new PlacementSyncCapture(edits, replaced.Count);
    }

    /// <summary>Takes in another computer's values, in any order and any number of times. Returns whether anything was new.</summary>
    public bool Merge(IEnumerable<KeyValuePair<string, IReadOnlyList<PlacementSyncValue>>> incoming)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        var changed = false;
        foreach (var (key, values) in incoming)
        {
            var field = Get(key);
            var merged = field.Merge(values);
            if (!ReferenceEquals(merged, field))
            {
                Set(key, merged);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>What the local files should change to now. A conflict leaves this computer's own value where it is.</summary>
    /// <param name="unusable">Local fields that can't be shared as they are; a combined location with one of them keeps its rows.</param>
    public PlacementSyncPlan Plan(IReadOnlyDictionary<string, string> local, IReadOnlySet<string> held, IReadOnlySet<string>? unusable = null)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(held);
        var changes = new List<PlacementSyncChange>();
        var (waiting, kept) = (0, 0);
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        var rows = new Rows(Places, local);
        var combine = new List<PlacementSyncCombine>();
        foreach (var members in rows.Several)
        {
            if (held.Concat(unusable ?? new HashSet<string>()).Any(k => PlacementSyncKeys.PlaceOf(k) is { } p && members.Contains(p)))
            {
                kept++; // something typed there isn't saved yet, or can't be shared: the rows stay until it is settled
                continue;
            }

            combine.Add(CombineRows(members, rows, local, replaced));
        }

        var combining = combine.SelectMany(c => c.Others.Append(c.Row)).SelectMany(Places.Members).ToHashSet(StringComparer.Ordinal);
        var places = _fields.Where(f => f.Value.Values.Count > 0).Select(f => f.Key).Concat(local.Keys)
            .Where(k => k.StartsWith("place/", StringComparison.Ordinal) && k.EndsWith("/name", StringComparison.Ordinal)).Select(k => k.Split('/')[1]).ToHashSet(StringComparer.Ordinal);
        var sameName = SameNames().SelectMany(g => g).ToHashSet(StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (original, own) in _fields.ToArray())
        {
            if (own.Values.Count == 0 || original == PlacementSyncKeys.Order || !PlacementSyncKeys.IsKnown(original))
            {
                continue;
            }

            var key = original;
            IReadOnlyList<string> keys = [original];
            if (Places.Any && PlacementSyncKeys.PlaceOf(original) is { } belongs && Places.IsCombined(belongs))
            {
                if (combining.Contains(belongs))
                {
                    continue;
                }

                key = rows.RowOf(original) ?? PlacementSyncKeys.WithPlace(original, Places.Members(belongs).FirstOrDefault(places.Contains) ?? belongs);
                if (!done.Add(key))
                {
                    continue;
                }

                keys = rows.Shows(key);
            }

            var parts = key.Split('/');
            var current = PlacementSyncProjection.ValueOf(local, key);
            var values = keys.Count == 1 ? Get(keys[0]).Values : [.. keys.SelectMany(k => Get(k).Values)];
            var target = PlacementSyncKeys.IsAutomatic(key) || values.All(v => v.Value == values[0].Value) ? PlacementSyncField.PickOf(values) : null;
            if (parts[0] == "person")
            {
                var here = local.ContainsKey(PlacementSyncKeys.Person(parts[1], "name"));
                if (sameName.Contains(parts[1]) && (parts[2] == "name" || !here))
                {
                    continue; // the roster holds a name once; the owner gives one of them another name
                }

                target ??= here ? null : Least(parts[2], own);
            }
            else if (parts[0] == "place" && parts[2] is "name" or "visible" && current is null)
            {
                target ??= PlacementSyncField.PickOf(values); // a place must have some name to be shown at all; the conflict stays open
            }

            if (target is null)
            {
                if (keys.Count > 1)
                {
                    Settle(keys, current ?? string.Empty);
                }

                continue;
            }

            var text = AsShown(key, target.Value, rows);
            if (text == current)
            {
                Settle(keys, target.Value);
                continue;
            }

            if (held.Contains(key) || keys.Any(held.Contains))
            {
                kept++;
                continue;
            }

            if (parts[0] == "day" && parts[2] != "breaker" && IsClosedAgainstNames(key[..key.LastIndexOf('/')]))
            {
                continue;
            }

            var place = PlacementSyncKeys.PlaceOf(key) ?? (parts[0] == "range" && PlacementSyncText.TryRange(text, out var range) ? range.LocationId : null);
            if (place is not null && !Places.Members(place).Any(places.Contains))
            {
                waiting++;
                continue;
            }

            if (parts[0] == "day" && !string.IsNullOrEmpty(current) && !_decided.Overlaps(keys))
            {
                replaced.Add(parts[1]);
            }

            changes.Add(new PlacementSyncChange(key, current, text));
        }

        if (local.TryGetValue(PlacementSyncKeys.Order, out var order) && Get(PlacementSyncKeys.Order).Values.Count > 0)
        {
            var gone = combine.SelectMany(c => c.Others).ToHashSet(StringComparer.Ordinal);
            order = string.Join(' ', order.Split(' ').Where(id => !gone.Contains(id)));
            var ids = order.Split(' ').Concat(changes.Where(c => c.Key.StartsWith("place/", StringComparison.Ordinal) && c.Key.EndsWith("/name", StringComparison.Ordinal)).Select(c => c.Key.Split('/')[1])).ToHashSet(StringComparer.Ordinal);
            var wanted = OrderOf(ids);
            if (wanted == order)
            {
                Set(PlacementSyncKeys.Order, WithShownOrder(order));
            }
            else if (held.Contains(PlacementSyncKeys.Order))
            {
                kept++;
            }
            else
            {
                changes.Add(new PlacementSyncChange(PlacementSyncKeys.Order, order, wanted));
            }
        }

        return new PlacementSyncPlan(changes, waiting, kept, replaced.Count, combine);
    }

    /// <summary>Records that these values are now in the local files. <paramref name="order"/> is the order as it was written.</summary>
    public void MarkWritten(IEnumerable<PlacementSyncChange> changes, string? order = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        foreach (var change in changes)
        {
            if (change.Key == PlacementSyncKeys.Order)
            {
                Set(change.Key, WithShownOrder(order ?? change.Value));
                continue;
            }

            var value = AsRecorded(change.Key, change.Value);
            foreach (var key in OriginalsOf(change.Key))
            {
                var field = Get(key);
                Set(key, field with { Shown = field.Find(value) });
            }
        }
    }

    public IReadOnlyList<PlacementSyncConflict> Conflicts() => [.. ConflictsOf(_ => true).OrderBy(c => c.Id, StringComparer.Ordinal)];

    private List<PlacementSyncConflict> ConflictsOf(Func<string, bool> isWanted)
    {
        var found = new List<PlacementSyncConflict>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (original, field) in _fields)
        {
            if (field.Values.Count == 0 || !isWanted(original))
            {
                continue;
            }

            var key = Places.CanonicalKey(original);
            var isCombined = Places.Any && PlacementSyncKeys.PlaceOf(original) is { } place && Places.IsCombined(place);
            if (isCombined && !done.Add(key))
            {
                continue;
            }

            if (!PlacementSyncKeys.IsAutomatic(key) && PlacementSyncKeys.IsKnown(key) && (isCombined ? IsConflict(key) : field.IsConflict))
            {
                found.Add(Conflict(key, PlacementSyncConflictKind.Values, [key]));
            }

            if (key.StartsWith("day/", StringComparison.Ordinal) && key.EndsWith("/closed", StringComparison.Ordinal))
            {
                var row = key[..^"/closed".Length];
                string[] keys = [key, row + "/close", row + "/open"];
                if (!keys.Any(IsConflict) && IsClosedAgainstNames(row))
                {
                    found.Add(Conflict(row + "/closed-and-names", PlacementSyncConflictKind.ClosedAndNames, keys));
                }
            }
        }

        foreach (var group in SameNames().Where(g => g.All(id => isWanted(PlacementSyncKeys.Person(id, "name")))))
        {
            found.Add(Conflict("person/" + string.Join('+', group) + "/same-name", PlacementSyncConflictKind.SameName, [.. group.Select(id => PlacementSyncKeys.Person(id, "name"))]));
        }

        return found;
    }

    /// <summary>The user was shown these choices: from now on a new value typed in that field settles them.</summary>
    public bool MarkShown(string conflictId, string token)
    {
        if (Conflicts().FirstOrDefault(c => c.Id == conflictId) is not { } conflict || conflict.Token != token)
        {
            return false;
        }

        foreach (var key in conflict.Candidates.Select(c => c.Key).Distinct().SelectMany(OriginalsOf).Where(k => Get(k).Values.Count > 0).ToArray())
        {
            var field = Get(key);
            Set(key, field with { Reviewed = field.SeenByAll });
        }

        return true;
    }

    /// <summary>
    /// The user's decision. It is a new value that takes every choice into account, so it settles the conflict on every computer, and no
    /// older file can bring another choice back. If another computer decided otherwise meanwhile, that is a new conflict.
    /// </summary>
    public PlacementSyncDecisionStatus Decide(string conflictId, string token, PlacementSyncDecision decision, string computer, long number)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (Conflicts().FirstOrDefault(c => c.Id == conflictId) is not { } conflict)
        {
            return PlacementSyncDecisionStatus.NotFound;
        }

        if (conflict.Token != token)
        {
            return PlacementSyncDecisionStatus.Stale;
        }

        var keys = conflict.Candidates.Select(c => c.Key).Distinct(StringComparer.Ordinal).ToArray();
        switch (conflict.Kind, decision.Kind)
        {
            case (PlacementSyncConflictKind.Values, PlacementSyncDecisionKind.Use) when PlacementSyncKeys.IsValid(keys[0], decision.Value):
                Put(keys[0], decision.Value, RelatedShown(keys[0], decision.Value));
                return PlacementSyncDecisionStatus.Decided;

            case (PlacementSyncConflictKind.ClosedAndNames, PlacementSyncDecisionKind.Names):
                Put(keys.Single(k => k.EndsWith("/closed", StringComparison.Ordinal)), string.Empty, null);
                return PlacementSyncDecisionStatus.Decided;

            case (PlacementSyncConflictKind.ClosedAndNames, PlacementSyncDecisionKind.Closed):
                foreach (var key in keys.Where(k => !k.EndsWith("/closed", StringComparison.Ordinal) && ValuesOf(k).Any(v => v.Value.Length > 0)))
                {
                    Put(key, string.Empty, null);
                }

                return PlacementSyncDecisionStatus.Decided;

            case (PlacementSyncConflictKind.ClosedAndNames, PlacementSyncDecisionKind.ClosedAndNames):
                var names = keys.Where(k => !k.EndsWith("/closed", StringComparison.Ordinal))
                    .Select(k => KeyValuePair.Create(k[(k.LastIndexOf('/') + 1)..], (IReadOnlyList<string>)[.. ValuesOf(k).Select(v => v.Value).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal)]))
                    .Where(p => p.Value.Count > 0);
                Put(keys.Single(k => k.EndsWith("/closed", StringComparison.Ordinal)), PlacementDay.ClosedValue, new SortedDictionary<string, IReadOnlyList<string>>(names.ToDictionary(), StringComparer.Ordinal));
                return PlacementSyncDecisionStatus.Decided;

            case (PlacementSyncConflictKind.SameName, PlacementSyncDecisionKind.Rename)
                when keys.Contains(PlacementSyncKeys.Person(decision.Person, "name")) && CanBeName(decision.Value, decision.Person):
                Put(PlacementSyncKeys.Person(decision.Person, "name"), decision.Value, null);
                return PlacementSyncDecisionStatus.Decided;

            case (PlacementSyncConflictKind.SameName, PlacementSyncDecisionKind.Deactivate)
                when keys.Contains(PlacementSyncKeys.Person(decision.Person, "name")) && ValuesOf(PlacementSyncKeys.Person(decision.Person, "active")).Any(v => v.Value != PlacementSyncKeys.Inactive):
                Put(PlacementSyncKeys.Person(decision.Person, "active"), PlacementSyncKeys.Inactive, null);
                return PlacementSyncDecisionStatus.Decided;

            default:
                return PlacementSyncDecisionStatus.Invalid;
        }

        // Every original that has a value gets the decision, with its own version.
        void Put(string key, string value, IReadOnlyDictionary<string, IReadOnlyList<string>>? with)
        {
            foreach (var original in OriginalsOf(key).Where(k => Get(k).Values.Count > 0))
            {
                var field = Get(original);
                var seen = field.SeenByAll.Combine(field.Shown?.Seen ?? PlacementSyncVersion.None).With(computer, number);
                Set(original, field with { Values = [new PlacementSyncValue(value, seen, with)], Reviewed = null });
                _decided.Add(original);
            }
        }
    }

    private bool CanBeName(string name, string person) =>
        PlacementSyncKeys.IsValid(PlacementSyncKeys.Person(person, "name"), name)
        && name.Length <= AdmissionsRoster.MaxNameLength && !name.Contains('/', StringComparison.Ordinal) && !name.Contains(',', StringComparison.Ordinal)
        && !People().Any(p => p.Id != person && p.Name == AdmissionsRoster.Normalize(name));

    private IEnumerable<(string Id, string Name)> People() => _fields
        .Where(f => f.Key.StartsWith("person/", StringComparison.Ordinal) && f.Key.EndsWith("/name", StringComparison.Ordinal) && f.Value.Values.Count > 0)
        .Select(f => (Id: f.Key.Split('/')[1], Name: AdmissionsRoster.Normalize(f.Value.Pick().Value)));

    private IEnumerable<string[]> SameNames() => People().GroupBy(p => p.Name, StringComparer.Ordinal).Where(g => g.Count() > 1)
        .Select(g => g.Select(p => p.Id).Order(StringComparer.Ordinal).ToArray()).OrderBy(g => g[0], StringComparer.Ordinal).ToArray();

    /// <summary>
    /// For a person who isn't on this roster yet while a detail is in conflict: the value that allows less. A disagreement never makes
    /// anyone eligible for a position (Admissions One is for Supervisor &amp; Above); the conflict stays open.
    /// </summary>
    private static PlacementSyncValue Least(string part, PlacementSyncField field) =>
        field.Find(part == "role" ? nameof(AdmissionsRosterGroup.TeamLead) : PlacementSyncKeys.Inactive) ?? field.Pick();

    /// <summary>Closed on one computer and names changed on another, neither knowing the other (approved design §9.1).</summary>
    private bool IsClosedAgainstNames(string row) =>
        ValuesOf(row + "/closed").Where(v => v.Value.Length > 0).Any(closed => new[] { "open", "close" }.Any(part =>
            ValuesOf($"{row}/{part}").Any(name => name.Value.Length > 0 && !closed.Knew(part, name.Value) && !name.Knew("closed", closed.Value))));

    private static IReadOnlyDictionary<string, IReadOnlyList<string>>? Related(IReadOnlyDictionary<string, string> local, string key)
    {
        if (local.GetValueOrDefault(key) is not { Length: > 0 } || !key.StartsWith("day/", StringComparison.Ordinal))
        {
            return null;
        }

        var row = key[..key.LastIndexOf('/')];
        var parts = key.EndsWith("/closed", StringComparison.Ordinal) ? ["open", "close"] : key.Contains("/breaker/", StringComparison.Ordinal) ? Array.Empty<string>() : ["closed"];
        var related = parts.Where(p => local.GetValueOrDefault($"{row}/{p}") is { Length: > 0 }).ToDictionary(p => p, p => (IReadOnlyList<string>)[local[$"{row}/{p}"]]);
        return related.Count == 0 ? null : new SortedDictionary<string, IReadOnlyList<string>>(related, StringComparer.Ordinal);
    }

    private IReadOnlyDictionary<string, IReadOnlyList<string>>? RelatedShown(string key, string value)
    {
        if (!key.StartsWith("day/", StringComparison.Ordinal))
        {
            return null;
        }

        var row = key[..key.LastIndexOf('/')];
        var shown = new[] { "open", "close", "closed" }.Select(p => $"{row}/{p}")
            .Select(k => (Key: k, Value: OriginalsOf(k).Select(o => Get(o).Shown?.Value).FirstOrDefault(v => v is { Length: > 0 }))).Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value!);
        shown[key] = value;
        return Related(shown, key);
    }

    private PlacementSyncConflict Conflict(string id, PlacementSyncConflictKind kind, string[] keys)
    {
        var candidates = new List<PlacementSyncCandidate>();
        foreach (var key in keys)
        {
            // Equal text from several originals is one choice.
            var values = ValuesOf(key).GroupBy(v => v.Value, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => (Value: g.Key, Seen: g.Aggregate(PlacementSyncVersion.None, (seen, v) => seen.Combine(v.Seen)))).ToArray();
            candidates.AddRange(values.Select(v => new PlacementSyncCandidate(
                key,
                v.Value,
                v.Seen,
                [.. v.Seen.Entries.Where(e => values.All(o => o.Value == v.Value || o.Seen[e.Key] < e.Value)).Select(e => e.Key)],
                OriginalsOf(key).Any(k => Get(k).Shown?.Value == v.Value))));
        }

        var originals = keys.SelectMany(OriginalsOf).Where(k => Get(k).Values.Count > 0).ToArray();
        var text = string.Join('\n', originals.SelectMany(k => Get(k).Values.Select(v => $"{k}\t{v.Value}\t{v.Seen}")));
        var token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
        return new PlacementSyncConflict(id, kind, candidates, token, originals.All(k => Get(k) is var f && f.Reviewed?.Includes(f.SeenByAll) == true));
    }

    private bool IsKnownOrder(string local)
    {
        var field = Get(PlacementSyncKeys.Order);
        if (field.Values.Count == 0 || field.Shown?.Value == local || OrderOf(local.Split(' ').ToHashSet(StringComparer.Ordinal)) != local)
        {
            return field.Shown?.Value == local;
        }

        Set(PlacementSyncKeys.Order, WithShownOrder(local));
        return true;
    }

    private PlacementSyncField WithShownOrder(string order)
    {
        var field = Get(PlacementSyncKeys.Order);
        var shown = new PlacementSyncValue(order, field.SeenByAll);
        return PlacementSyncField.Same(field.Shown, shown) ? field : field with { Shown = shown };
    }

    /// <summary>
    /// The order of these places: the chosen one, with each place it doesn't list after the one it follows in another computer's order,
    /// and any other at the end. The same on every computer that knows the same; never loses a place.
    /// </summary>
    private string OrderOf(IReadOnlySet<string> ids)
    {
        var field = Get(PlacementSyncKeys.Order);
        var result = new List<string>();
        foreach (var order in field.Values.Except([field.Pick()]).Prepend(field.Pick()).Select(v => Present(v.Value.Split(' '))))
        {
            for (var i = 0; i < order.Length; i++)
            {
                if (ids.Contains(order[i]) && !result.Contains(order[i]))
                {
                    var after = order[..i].LastOrDefault(result.Contains);
                    result.Insert(after is null ? (result.Count == 0 || i == 0 ? 0 : result.Count) : result.IndexOf(after) + 1, order[i]);
                }
            }
        }

        return string.Join(' ', result.Concat(ids.Except(result).Order(StringComparer.Ordinal)));

        // A combined location stands where its own row is listed, otherwise where another original of it is.
        string[] Present(string[] order) => !Places.Any ? order : [.. order
            .Select(id => ids.Contains(id) ? id : Places.Members(id).FirstOrDefault(ids.Contains) is { } row && !order.Contains(row) ? row : id)
            .Distinct(StringComparer.Ordinal)];
    }

    private PlacementSyncField Get(string key) => _fields.GetValueOrDefault(key, PlacementSyncField.Empty);

    private void Set(string key, PlacementSyncField field)
    {
        if (!ReferenceEquals(_fields.GetValueOrDefault(key), field))
        {
            _fields[key] = field;
            if (PlacementSyncKeys.IsSameAs(key))
            {
                _places = null;
            }

            ChangedParts.Add(PlacementSyncKeys.PartOf(key));
        }
    }
}
