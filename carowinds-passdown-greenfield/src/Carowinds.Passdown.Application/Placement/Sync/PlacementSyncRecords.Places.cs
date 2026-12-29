using System.Security.Cryptography;
using System.Text;

namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>
/// Phase 43D3A: combined locations. Their originals keep their own fields; this part looks at them together. See
/// <c>docs/phase43d3a-placement-architecture-conformance-corrections.md</c> §1.
/// </summary>
public sealed partial class PlacementSyncRecords
{
    /// <summary>
    /// Records the owner's decision that two locations are one place. It is a new field of one of them; nothing else is changed or moved.
    /// False when they already are one, or can't be.
    /// </summary>
    public bool Combine(string one, string other, string computer, long number)
    {
        if (Places.AreOne(one, other) || !Exists(one) || !Exists(other) || new[] { one, other }.Any(p => PlacementSyncKeys.IsBuiltIn(p) || PlacementSyncKeys.IsLocalOnlyId(p)))
        {
            return false;
        }

        var (low, high) = string.CompareOrdinal(Places.Canonical(one), Places.Canonical(other)) < 0
            ? (Places.Canonical(one), Places.Canonical(other)) : (Places.Canonical(other), Places.Canonical(one));
        var key = PlacementSyncKeys.SameAs(high); // a canonical id never has this field yet, so no earlier decision is replaced
        Set(key, Get(key).Merge([new PlacementSyncValue(low, PlacementSyncVersion.None.With(computer, number))]));
        return true;

        bool Exists(string id) => Places.Members(id).Any(p => Get(PlacementSyncKeys.Place(p, "name")).Values.Count > 0);
    }

    /// <summary>Different locations with one name, two at a time. Only a name in common: whether they are one place is the owner's to say.</summary>
    public IReadOnlyList<(string One, string Other)> SameNamedPlaces() => [.. _fields
        .Where(f => f.Key.StartsWith("place/", StringComparison.Ordinal) && f.Key.EndsWith("/name", StringComparison.Ordinal) && f.Value.Values.Count > 0)
        .Select(f => Places.Canonical(f.Key.Split('/')[1])).Where(id => !PlacementSyncKeys.IsBuiltIn(id)).Distinct(StringComparer.Ordinal)
        .GroupBy(id => AdmissionsRoster.Normalize(NameOf(id)), StringComparer.Ordinal)
        .Select(g => g.Order(StringComparer.Ordinal).ToArray())
        .SelectMany(g => g.SelectMany((one, i) => g.Skip(i + 1).Select(other => (one, other))))
        .OrderBy(p => p.one, StringComparer.Ordinal).ThenBy(p => p.other, StringComparer.Ordinal)];

    /// <summary>What combining two locations would do, worked out on a copy. Null when they can't be combined.</summary>
    public PlacementSyncPlaceMerge? PreviewCombining(string one, string other)
    {
        var together = Copy();
        if (!together.Combine(one, other, "preview", 1))
        {
            return null;
        }

        var sides = new[] { one, other }.Select(id => Places.Members(id).ToHashSet(StringComparer.Ordinal)).ToArray();
        var all = sides[0].Union(sides[1]).ToHashSet(StringComparer.Ordinal);
        bool Belongs(string key) => PlacementSyncKeys.PlaceOf(key) is { } place && all.Contains(place);
        var known = ConflictsOf(Belongs).Select(c => (together.Places.CanonicalKey(c.Candidates[0].Key), string.Join('\n', c.Candidates.Select(x => x.Value)))).ToHashSet();
        var conflicts = together.ConflictsOf(Belongs).Where(c => !known.Contains((c.Candidates[0].Key, string.Join('\n', c.Candidates.Select(x => x.Value))))).OrderBy(c => c.Id, StringComparer.Ordinal).ToArray();

        var entries = sides.Select(side => _fields.Where(f => PlacementSyncKeys.PlaceOf(f.Key) is { } place && side.Contains(place) && f.Key.StartsWith("day/", StringComparison.Ordinal) && f.Value.Values.Any(v => v.Value.Length > 0))
            .GroupBy(f => together.Places.CanonicalKey(f.Key), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.SelectMany(f => f.Value.Values).Select(v => v.Value).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal)).ToArray();
        var text = string.Join('\n', _fields.Where(f => Belongs(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal).SelectMany(f => f.Value.Values.Select(v => $"{f.Key}\t{v.Value}\t{v.Seen}")));
        return new PlacementSyncPlaceMerge(
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))),
            History(one), History(other), together.History(one),
            entries[0].Keys.Select(k => k[4..14]).Intersect(entries[1].Keys.Select(k => k[4..14]), StringComparer.Ordinal).Count(),
            entries[0].Count(e => e.Value.Length == 1 && entries[1].TryGetValue(e.Key, out var values) && values.SequenceEqual(e.Value)),
            conflicts);
    }

    private string NameOf(string id) => PlacementSyncField.PickOf(Places.Members(id).Select(p => Get(PlacementSyncKeys.Place(p, "name"))).First(f => f.Values.Count > 0).Values).Value;

    private PlacementSyncPlaceHistory History(string id)
    {
        var members = Places.Members(id);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var dates = new SortedSet<string>(StringComparer.Ordinal);
        var choices = new HashSet<string>(StringComparer.Ordinal);
        var hasRule = false;
        foreach (var (key, field) in _fields.Where(f => f.Value.Values.Any(v => v.Value.Length > 0)))
        {
            if (PlacementSyncKeys.PlaceOf(key) is { } place)
            {
                if (!members.Contains(place))
                {
                    continue;
                }

                if (key.StartsWith("day/", StringComparison.Ordinal))
                {
                    dates.Add(key[4..14]);
                    if (!key.EndsWith("/closed", StringComparison.Ordinal))
                    {
                        names.Add(PlacementSyncKeys.WithPlace(key, members[0]));
                    }
                }
                else if (key.StartsWith("choice/", StringComparison.Ordinal))
                {
                    choices.Add(PlacementSyncKeys.WithPlace(key, members[0]));
                }

                hasRule |= key.StartsWith("rule/", StringComparison.Ordinal);
            }
            else if (key.StartsWith("range/", StringComparison.Ordinal) && field.Values.Any(v => PlacementSyncText.TryRange(v.Value, out var range) && members.Contains(range.LocationId)))
            {
                choices.Add(key);
            }
        }

        return new PlacementSyncPlaceHistory(
            members[0], NameOf(id),
            members.Select(p => Get(PlacementSyncKeys.Place(p, "visible"))).FirstOrDefault(f => f.Values.Count > 0)?.Pick().Value == PlacementSyncKeys.Hidden,
            [.. members.SelectMany(AddedOn).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            dates.Count, names.Count, Date(dates.Min), Date(dates.Max), hasRule, choices.Count);

        // The shared id of an old-style location ends with the computer that has it; a newer id is random, so its first versions tell.
        IEnumerable<string> AddedOn(string place) => place.Split('-')[^1] is var last && place.Contains("-", StringComparison.Ordinal) && PlacementSyncFileFormat.IsComputer(last) && place.Split('-').Length > 2
            ? [last] : Get(PlacementSyncKeys.Place(place, "name")).Values.SelectMany(v => v.Seen.Entries).Select(e => e.Key);

        static DateOnly? Date(string? text) => PlacementSyncKeys.TryDate(text, out var date) ? date : null;
    }

    /// <summary>The same field of every original of its location; only the field itself for anything else.</summary>
    private IEnumerable<string> OriginalsOf(string key) =>
        Places.Any && PlacementSyncKeys.PlaceOf(key) is { } place && Places.IsCombined(place) ? Places.Members(place).Select(p => PlacementSyncKeys.WithPlace(key, p)) : [key];

    private IEnumerable<PlacementSyncValue> ValuesOf(string key) => OriginalsOf(key).SelectMany(k => Get(k).Values);

    private bool IsConflict(string key) => ValuesOf(key).Select(v => v.Value).Distinct(StringComparer.Ordinal).Skip(1).Any();

    /// <summary>Notes what a row shows now, for every original it stands for; an original whose value isn't shown has not been seen.</summary>
    private void Settle(IReadOnlyList<string> keys, string value)
    {
        foreach (var key in keys)
        {
            var field = Get(key);
            var shown = field.Find(value) ?? (field.Shown?.Value == value ? field.Shown : null);
            if (!PlacementSyncField.Same(field.Shown, shown))
            {
                Set(key, field with { Shown = shown });
            }
        }
    }

    /// <summary>A date range names its location inside its value. The text as recorded, when the local one only names another original of the same location.</summary>
    private string AsRecorded(string key, string text)
    {
        if (!Places.Any || !key.StartsWith("range/", StringComparison.Ordinal) || !PlacementSyncText.TryRange(text, out var range))
        {
            return text;
        }

        var field = Get(key);
        return field.Values.Append(field.Shown).OfType<PlacementSyncValue>().Select(v => v.Value)
            .FirstOrDefault(v => PlacementSyncText.TryRange(v, out var known) && Places.AreOne(known.LocationId, range.LocationId) && PlacementSyncText.Range(known, range.LocationId) == text) ?? text;
    }

    private string AsShown(string key, string value, Rows rows) =>
        Places.Any && key.StartsWith("range/", StringComparison.Ordinal) && PlacementSyncText.TryRange(value, out var range) && Places.IsCombined(range.LocationId)
            ? PlacementSyncText.Range(range, rows.PlaceOf(range.LocationId)) : value;

    /// <summary>
    /// One row for several originals this computer has. Where they agree, or only one has an entry, that; where they don't, what the
    /// remaining row shows already, else what the first of the others shows. The conflict itself stays open either way.
    /// </summary>
    private PlacementSyncCombine CombineRows(IReadOnlyList<string> members, Rows rows, IReadOnlyDictionary<string, string> local, HashSet<string> replaced)
    {
        var (row, others) = (members[0], members.Skip(1).ToArray());
        var expected = local.Where(l => PlacementSyncKeys.PlaceOf(l.Key) is { } p && members.Contains(p)).ToDictionary(StringComparer.Ordinal);
        var all = Places.Members(row);
        var fields = _fields.Where(f => f.Value.Values.Count > 0 && PlacementSyncKeys.IsKnown(f.Key)).Select(f => f.Key).Concat(expected.Keys)
            .Where(k => PlacementSyncKeys.PlaceOf(k) is { } p && all.Contains(p)).Select(k => PlacementSyncKeys.WithPlace(k, row)).Distinct(StringComparer.Ordinal);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in fields)
        {
            var known = ValuesOf(key).ToArray();
            var here = expected.GetValueOrDefault(key);
            var value = key.StartsWith("day/", StringComparison.Ordinal) && IsClosedAgainstNames(key[..key.LastIndexOf('/')]) ? expected.GetValueOrDefault(PlacementSyncKeys.WithPlace(key, ShownOn(key[..key.LastIndexOf('/')])))
                : known.Length > 0 && (PlacementSyncKeys.IsAutomatic(key) || known.All(v => v.Value == known[0].Value)) ? PlacementSyncField.PickOf(known).Value
                : here is { Length: > 0 } || Get(key).Shown is { Value.Length: 0 } ? here
                : others.Select(o => expected.GetValueOrDefault(PlacementSyncKeys.WithPlace(key, o))).FirstOrDefault(v => v is { Length: > 0 });
            if (value is { Length: > 0 })
            {
                values[key] = value;
            }

            if (key.StartsWith("day/", StringComparison.Ordinal) && here is { Length: > 0 } && here != value)
            {
                replaced.Add(key[4..14]);
            }
        }

        return new PlacementSyncCombine(row, others, expected, values);

        string ShownOn(string date) => members.FirstOrDefault(m => new[] { "open", "close", "closed" }.Any(p => expected.ContainsKey(PlacementSyncKeys.WithPlace($"{date}/{p}", m)))) ?? row;
    }

    /// <summary>Records that a combined location now has one row in one of the local files.</summary>
    /// <param name="isInFile">The fields that file holds.</param>
    public void MarkCombined(PlacementSyncCombine combine, Func<string, bool> isInFile)
    {
        ArgumentNullException.ThrowIfNull(combine);
        ArgumentNullException.ThrowIfNull(isInFile);
        var members = Places.Members(combine.Row);
        foreach (var key in _fields.Keys.Where(k => PlacementSyncKeys.PlaceOf(k) is { } p && members.Contains(p) && PlacementSyncKeys.IsKnown(k) && isInFile(k)).Select(k => PlacementSyncKeys.WithPlace(k, combine.Row)).Distinct(StringComparer.Ordinal).ToArray())
        {
            Settle([.. OriginalsOf(key)], combine.Values.GetValueOrDefault(key, string.Empty));
        }
    }

    /// <summary>Which row of the local files stands for which original. Without combined locations every field stands for itself.</summary>
    private sealed class Rows
    {
        private readonly PlacementSyncPlaces _places;
        private readonly HashSet<string> _listed = new(StringComparer.Ordinal);
        private readonly HashSet<string> _dated = new(StringComparer.Ordinal);
        private readonly HashSet<string> _ruled = new(StringComparer.Ordinal);

        public Rows(PlacementSyncPlaces places, IReadOnlyDictionary<string, string> local)
        {
            _places = places;
            if (!places.Any)
            {
                return;
            }

            foreach (var key in local.Keys)
            {
                if (PlacementSyncKeys.PlaceOf(key) is { } place && places.IsCombined(place))
                {
                    (key.StartsWith("day/", StringComparison.Ordinal) ? _dated : PlacementSyncKeys.IsInRulesFile(key) ? _ruled : _listed).Add(place);
                }
            }
        }

        /// <summary>Combined locations with more than one original in the local files, each with the one whose row stays first.</summary>
        public IEnumerable<IReadOnlyList<string>> Several => _places.Groups
            .Select(g => (IReadOnlyList<string>)[.. g.Where(p => _listed.Contains(p) || _dated.Contains(p) || _ruled.Contains(p)).OrderBy(p => _listed.Contains(p) ? 0 : 1).ThenBy(p => p, StringComparer.Ordinal)])
            .Where(g => g.Count > 1);

        /// <summary>The local field that shows this one, or null when the location isn't here.</summary>
        public string? RowOf(string key) =>
            PlacementSyncKeys.PlaceOf(key) is not { } place || !_places.IsCombined(place) || IsHere(place, key) ? key
            : Listed(place) is { } row ? PlacementSyncKeys.WithPlace(key, row) : null;

        /// <summary>Every original field this local one stands for, its own first.</summary>
        public IReadOnlyList<string> Shows(string key) =>
            PlacementSyncKeys.PlaceOf(key) is { } place && _places.IsCombined(place) && (Listed(place) ?? place) == place
                ? [key, .. _places.Members(place).Where(p => p != place && !IsHere(p, key)).Select(p => PlacementSyncKeys.WithPlace(key, p))]
                : [key];

        public string PlaceOf(string place) => _listed.Contains(place) ? place : Listed(place) ?? place;

        private string? Listed(string place) => _places.Members(place).FirstOrDefault(_listed.Contains);

        private bool IsHere(string place, string key) => _listed.Contains(place) || (key.StartsWith("day/", StringComparison.Ordinal) ? _dated : _ruled).Contains(place);
    }
}
