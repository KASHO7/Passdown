namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>
/// Phase 43D2B: one value of a field with its version. Empty text is an explicit clear (or removal), which is a value like any
/// other. <paramref name="With"/> is what the related fields showed when the value was chosen (a location's Closed choice and its
/// names), so a Closed choice made knowing the names is told apart from one made on another computer at the same time.
/// </summary>
public sealed record PlacementSyncValue(string Value, PlacementSyncVersion Seen, IReadOnlyDictionary<string, IReadOnlyList<string>>? With = null)
{
    public bool Knew(string related, string value) => With is not null && With.TryGetValue(related, out var values) && values.Contains(value);

    internal static IReadOnlyDictionary<string, IReadOnlyList<string>>? Combine(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? one, IReadOnlyDictionary<string, IReadOnlyList<string>>? other)
    {
        if (one is null || other is null)
        {
            return one ?? other;
        }

        return new SortedDictionary<string, IReadOnlyList<string>>(
            one.Concat(other).GroupBy(p => p.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.SelectMany(p => p.Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]),
            StringComparer.Ordinal);
    }
}

/// <summary>
/// Phase 43D2B (approved Phase 43C design §7.2, §7.3): everything one computer knows about one field.
/// <para><see cref="Values"/>: every value not superseded by another, at most one entry per distinct text, sorted by text. One entry
/// is agreement; more are a conflict, and stay until a value that takes all of them into account exists. Combining is
/// commutative, associative in its values, and repeating it changes nothing, so delivery order and repeats don't matter.</para>
/// <para><see cref="Shown"/>: what this computer's own Placement file had when last looked at. A received value is not "seen" until it
/// was written there; so an edit made meanwhile is a conflict, never a silent winner or loser.</para>
/// <para><see cref="Reviewed"/>: the versions of a conflict that was shown to the user here. Only after that does typing a new value
/// settle the conflict (approved design §9.2).</para>
/// </summary>
public sealed record PlacementSyncField(IReadOnlyList<PlacementSyncValue> Values, PlacementSyncValue? Shown, PlacementSyncVersion? Reviewed = null)
{
    public static PlacementSyncField Empty { get; } = new([], null);

    public PlacementSyncValue? Find(string value) => Values.FirstOrDefault(v => v.Value == value);

    public bool IsConflict => Values.Count > 1;

    public PlacementSyncVersion SeenByAll => Values.Aggregate(PlacementSyncVersion.None, (seen, v) => seen.Combine(v.Seen));

    /// <summary>Takes in values from anywhere. Returns this same instance when nothing is new.</summary>
    public PlacementSyncField Merge(IEnumerable<PlacementSyncValue> incoming)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        var values = Values.ToList();
        foreach (var value in incoming)
        {
            var same = values.FindIndex(v => v.Value == value.Value);
            if (same < 0)
            {
                values.Add(value);
            }
            else if (value.Seen.Supersedes(values[same].Seen))
            {
                values[same] = value;
            }
            else if (!values[same].Seen.Supersedes(value.Seen))
            {
                // The same text chosen twice independently: agreement.
                values[same] = new PlacementSyncValue(value.Value, values[same].Seen.Combine(value.Seen), PlacementSyncValue.Combine(values[same].With, value.With));
            }
        }

        var kept = values.Where(v => !values.Any(o => o.Seen.Supersedes(v.Seen))).OrderBy(v => v.Value, StringComparer.Ordinal).ToArray();
        return SameValues(kept, Values) ? this : this with { Values = kept };
    }

    public static bool SameValues(IReadOnlyList<PlacementSyncValue> one, IReadOnlyList<PlacementSyncValue> other) =>
        one.Count == other.Count && one.Zip(other).All(p => Same(p.First, p.Second));

    public static bool Same(PlacementSyncValue? one, PlacementSyncValue? other) =>
        ReferenceEquals(one, other) || (one is not null && other is not null && one.Value == other.Value && one.Seen.Equals(other.Seen) && SameWith(one.With, other.With));

    private static bool SameWith(IReadOnlyDictionary<string, IReadOnlyList<string>>? one, IReadOnlyDictionary<string, IReadOnlyList<string>>? other) =>
        ReferenceEquals(one, other)
        || (one is not null && other is not null && one.Count == other.Count && one.All(p => other.TryGetValue(p.Key, out var values) && values.SequenceEqual(p.Value)));

    /// <summary>
    /// The value used where the approved design decides without asking (order and colour, decision D4): the same on every computer
    /// that knows the same values. The others stay known until the next change.
    /// </summary>
    public PlacementSyncValue Pick() => PickOf(Values);

    /// <summary>Phase 43D3A: the same choice among the values of several originals of one combined location.</summary>
    public static PlacementSyncValue PickOf(IEnumerable<PlacementSyncValue> values) =>
        values.OrderByDescending(v => v.Seen.Entries.Sum(e => (decimal)e.Value)).ThenBy(v => v.Seen.ToString(), StringComparer.Ordinal).ThenBy(v => v.Value, StringComparer.Ordinal).First();
}
